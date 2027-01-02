using System.Text.Json;
using BrainSpawn.Brain;
using SpawnDev.AI;
using SpawnDev.AI.Hive;
using SpawnDev.AI.Server;
using SpawnDev.Hive.Membership;
using SpawnDev.RTC;
using SpawnDev.SpawnJS.Cryptography;
using SpawnDev.Swarm.Handshake;
using SpawnDev.Swarm.Identity;
using SpawnDev.Swarm.Pairing;
using SpawnDev.Swarm.Registry;
using SpawnDev.Swarm.Transport;

namespace BrainSpawn.Hive;

/// <summary>
/// This device's place in the hive. The devices of one user find each other through a hub and then talk directly, encrypted from end to end. Every one has a key that never leaves
/// it. The device that began the hive signs the list of those that belong to it, and nobody else gets a connection.
/// </summary>
/// <param name="lender">The models of this device.</param>
/// <param name="desk">The assistants of this device. Null: it has none to lend.</param>
/// <param name="key">The name under which the system or the browser keeps this device's key.</param>
/// <param name="name">What this device could be called.</param>
/// <param name="hub">Where a hive that begins here meets. Null: <see cref="Hub"/>.</param>
/// <param name="wire">Carries files to the others and from them. Null: none go either way.</param>
public sealed class HiveHome(IPortableCrypto crypto, IHiveRecords records, ILender lender, AssistantDesk? desk, string key, string name, Action<string> log, string? hub = null, IPieceWire? wire = null) : IHive, IAsyncDisposable
{
    public const string Hub = "wss://hub.spawndev.com:44365/announce";
    const string HubFindsAddresses = "stun:hub.spawndev.com:3478";
    static readonly TimeSpan InviteLasts = TimeSpan.FromMinutes(10);
    const int FindingTakes = 15_000; // milliseconds after the start in which a device that is not here may just not have been found yet
    const int ChoosingWaits = 4000; // the same, when another device could answer instead
    static readonly TimeSpan WorkTakes = TimeSpan.FromSeconds(1.5); // whoever has not said by then how busy it is, is not there or cannot be fast

    /// <summary>Another device with a connection to this one.</summary>
    sealed class Neighbour(string id, SwarmSession session)
    {
        public string Id => id;
        public SwarmSession Session => session;
        public HiveAiClient Client { get; set; } = null!;
        public HiveFiles? Files { get; set; }
        public bool Relayed { get; set; }
        public List<ComingModel>? Coming { get; set; }
        public string? Kept { get; set; }
    }

    readonly SemaphoreSlim _turn = new(1), _writing = new(1), _looking = new(1);
    readonly Lock _lock = new();
    readonly Dictionary<string, Neighbour> _near = [];
    TaskCompletionSource _offerChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    (TaskCompletionSource Since, long At, DeviceOffer Offer)? _offer;
    string? _wrongLook; // why the last look at it failed
    SwarmKey? _key;
    HiveRecord? _record;
    HiveMember? _member;
    volatile bool _saves; // since it went in, and until it stops
    volatile bool _over; // closed for good
    CancellationTokenSource? _inviting, _joining;
    TaskCompletionSource<bool>? _same;
    HiveInvite? _invite;
    HiveJoining? _join;
    string? _said;
    bool _wrong;
    int _version = Random.Shared.Next(1 << 30); // after a restart too it is another one
    long _entered;

    /// <summary>How often it looks whether a connection is direct. It can change while the connection is open.</summary>
    public TimeSpan LooksAtRoutes { get; set; } = TimeSpan.FromSeconds(30);

    public event Action? Changed;

    readonly TaskCompletionSource _known = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Known => _known.Task;

    public HiveState State
    {
        get
        {
            lock (_lock)
            {
                var list = List();
                return new(_record is not null, Owns(list), _record?.Lends ?? true, _record is null || list is null ? [] : [.. list.Members.Where(m => !list.IsRevoked(m.DevicePublicKey)).Select(m =>
                {
                    var (id, near) = (Id(m.DevicePublicKey), _near.GetValueOrDefault(Id(m.DevicePublicKey)));
                    return new HiveDevice(id, m.Label, list.IsActiveOwner(m.DevicePublicKey), IsMe(m.DevicePublicKey), near is not null || IsMe(m.DevicePublicKey), near?.Relayed ?? false, _record.Offers?.GetValueOrDefault(id) is { } offer ? offer with { Coming = near?.Coming } : null);
                }).OrderByDescending(d => d.Me).ThenByDescending(d => d.Here).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)], _invite, _join, false, _said, _wrong, name, _version, _record?.LendsAssistants ?? false, _record?.TakesModels ?? false, Claims(list));
            }
        }
    }

    /// <summary>To be called with the lock.</summary>
    List<HiveClaim>? Claims(SwarmRegistry? list) => _member?.Conflict is not { } conflict ? null : [.. new[] { conflict.Accepted, conflict.Rival }.Select(r =>
        new HiveClaim(Id(r.NewRoot), list?.Members.FirstOrDefault(m => m.DevicePublicKey.AsSpan().SequenceEqual(r.NewRoot))?.Label, r.ComparisonCode, IsMe(r.NewRoot))).OrderBy(c => c.Code, StringComparer.Ordinal)];

    /// <summary>Who belongs to the hive. Before the hub has answered: as it was saved. To be called with the lock.</summary>
    SwarmRegistry? List() => _member?.Registry ?? (_record is { } record ? SwarmRegistry.FromWire(record.Registry) : null);

    static string Id(byte[] key) => Convert.ToHexString(key).ToLowerInvariant();
    bool IsMe(byte[] other) => _key is { } mine && mine.PublicKey.AsSpan().SequenceEqual(other);
    bool Owns(SwarmRegistry? list) => _key is { } mine && list?.IsActiveOwner(mine.PublicKey) == true;

    void Change(string? said = null, bool wrong = false, Action? change = null)
    {
        lock (_lock)
        {
            change?.Invoke();
            (_said, _wrong) = (said, wrong);
            _version++;
        }
        Changed?.Invoke();
    }

    /// <summary>A change that is no news: what was said last stays on the page.</summary>
    void Quietly(Action change)
    {
        lock (_lock) { change(); _version++; }
        Changed?.Invoke();
    }

    RTCPeerConnectionConfig Connections(string tracker) => new() { IceServers = tracker == Hub ? [new RTCIceServerConfig { Urls = [HubFindsAddresses] }] : [] };

    // ------------------------------------------------------------------ in and out

    /// <summary>Goes back into the hive this device belongs to, if there is one.</summary>
    /// <param name="connect">False only looks: who belongs to it is known then, and nobody is connected.</param>
    public async Task StartAsync(bool connect = true)
    {
        await _turn.WaitAsync();
        try
        {
            if (_member is not null || _over) return;
            var record = await records.ReadAsync();
            if (record is not null) await KeyAsync(); // to know which of the devices this one is
            Quietly(() => _record = record);
            _known.TrySetResult();
            if (record is not null && connect) await EnterAsync(record);
        }
        finally
        {
            _turn.Release();
            _known.TrySetResult();
        }
    }

    Task IHive.ConnectAsync() => StartAsync();

    /// <summary>Goes out of touch without leaving, so that another tab can take over. From then on this one saves nothing: it would put what it knows over what the other one has saved.</summary>
    public async Task StopAsync()
    {
        await StopInvitingAsync();
        await StopJoiningAsync();
        await _turn.WaitAsync();
        try
        {
            await CloseAsync();
            await _writing.WaitAsync(); // what came before this is saved
            _saves = false;
            _writing.Release();
        }
        finally { _turn.Release(); }
    }

    /// <summary>Waits until something is different from that version, but not for ever.</summary>
    public async Task<HiveState> AfterAsync(int version, TimeSpan most, CancellationToken stop)
    {
        var change = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged() => change.TrySetResult();
        Changed += OnChanged;
        try
        {
            if (State is { } now && now.Version != version) return now;
            await Task.WhenAny(change.Task, Task.Delay(most, stop));
            return State;
        }
        finally { Changed -= OnChanged; }
    }

    public async Task BeginAsync(string name)
    {
        await _turn.WaitAsync();
        try
        {
            if (_record is not null) throw new IOException("This device is already in a hive.");
            var mine = await KeyAsync();
            var (id, now) = (await SwarmKey.HiveIdAsync(crypto, mine.PublicKey), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            // A number that is higher than that of any list this device may have signed for an earlier hive, which has the same id.
            var list = await SwarmRegistry.CreateSignedAsync(mine, id, (ulong)now, [new(mine.PublicKey, SwarmRole.Coordinator, 10, Named(name), now)], [new(mine.PublicKey, Named(name), now)], []);
            var record = new HiveRecord(id, mine.PublicKey, list.ToWire(), hub ?? Hub);
            await records.WriteAsync(record);
            await EnterAsync(record);
        }
        finally { _turn.Release(); }
    }

    static string Named(string name) => name.Trim() is { Length: > 0 } given ? given[..Math.Min(given.Length, 40)] : "A device";

    async Task<SwarmKey> KeyAsync() => _key ??= await SwarmKey.LoadOrCreateAsync(crypto, key);

    async Task EnterAsync(HiveRecord record)
    {
        var mine = await KeyAsync();
        if (!SwarmRegistry.FromWire(record.Registry).HasRole(mine.PublicKey, SwarmRole.Worker)) // the browser has thrown the key away, or a new system has an old folder
        {
            await records.WriteAsync(null);
            Change("This device lost its key for the hive. Remove it from the hive on another device, then invite it again.", wrong: true);
            return;
        }
        Change(change: () => (_record, _entered) = (record, Environment.TickCount64));
        _saves = true;
        var member = await HiveMember.StartAsync(crypto, new HiveMembership(mine, record.Root, record.HiveId, record.Registry, record.Tracker) { TrustState = record.Trust }, null, new HiveMemberOptions
        {
            KeepRegistry = list => { Tell(list); return KeepAsync(r => r with { Registry = list }); },
            KeepTrustState = trust => KeepAsync(r => r with { Trust = trust }),
            OnSession = Meet,
            RtcConfig = Connections(record.Tracker),
            UseTrackerTurn = true,
            OnTurnWarning = line => log("hive: " + line),
            OnMember = Listen,
        });
        Quietly(() => _member = member);
        log($"hive: in, {member.Registry?.Members.Count} devices belong to it");
        if (record.Lost is not null) _ = ChangeAgainAsync(member);

        // Which list counts is the first question when two devices do not agree.
        void Tell(byte[] wire)
        {
            var list = SwarmRegistry.FromWire(wire);
            log($"hive: list {list.Seq} of {list.Members.FirstOrDefault(m => m.DevicePublicKey.AsSpan().SequenceEqual(list.Signer))?.Label ?? "a device that is not on it"}: {string.Join(", ", list.Members.Select(m => m.Label))}");
        }

        // Before it meets anybody: some of this is told only once, and a session can be there before the start has returned. What needs this device's turn waits until it is in.
        void Listen(HiveMember member)
        {
            member.SessionsChanged += _ => Quietly(() => { });
            member.RemovedFromHive += () => _ = RemovedAsync(member);
            member.RegistryForked += fork => _ = LostAsync(member, fork);
            member.RotationConflicted += _ => { log("hive: two devices have taken the place of the one that began it. The user has to choose"); Change(); };
            member.HandshakeFailed += result => log($"hive: {(result.Failure == HandshakeFailure.Timeout ? "no connection came about" : "a device was turned away")} ({result.Failure}: {result.Detail})");
            member.KeepRegistryFailed += ex => log($"hive: the list of devices could not be saved: {ex.Message}");
        }
    }

    /// <summary>Changes what is kept for the next start, one change at a time.</summary>
    async Task KeepAsync(Func<HiveRecord, HiveRecord> change)
    {
        await _writing.WaitAsync();
        try
        {
            HiveRecord record;
            lock (_lock)
            {
                if (_record is null || !_saves) return; // it has left meanwhile, or stopped
                record = _record = change(_record);
            }
            await records.WriteAsync(record);
        }
        finally { _writing.Release(); }
        Quietly(() => { });
    }

    async Task CloseAsync()
    {
        HiveMember? member;
        lock (_lock) { (member, _member) = (_member, null); _near.Clear(); }
        if (member is not null) await member.DisposeAsync(); // says goodbye
        Quietly(() => { });
    }

    public async Task LeaveAsync()
    {
        await StopInvitingAsync();
        await _turn.WaitAsync();
        try { await ForgetAsync("This device left the hive."); }
        finally { _turn.Release(); }
    }

    async Task ForgetAsync(string said, bool wrong = false)
    {
        await CloseAsync();
        await _writing.WaitAsync();
        try
        {
            await records.WriteAsync(null);
            Change(said, wrong, () => _record = null);
        }
        finally { _writing.Release(); }
    }

    async Task RemovedAsync(HiveMember member)
    {
        await _turn.WaitAsync();
        try { if (_member == member) await ForgetAsync("This device was removed from the hive.", wrong: true); }
        finally { _turn.Release(); }
    }

    // ------------------------------------------------------------------ more devices, and fewer

    public async Task InviteAsync()
    {
        await StopInvitingAsync();
        var mine = await KeyAsync();
        var (member, record, list) = await NowAsync();
        // When the device in the first place has just come, its list follows a moment later.
        for (var tries = 0; tries < 20 && !list.CanIntroduceDevices(mine.PublicKey) && State.Devices.Exists(d => d is { Me: false, Here: true } && d.Id == Id(list.PinnedRoot)); tries++)
        {
            await Task.Delay(250);
            (member, record, list) = await NowAsync();
        }
        if (!list.CanIntroduceDevices(mine.PublicKey))
        {
            var first = list.Current?.Members.FirstOrDefault(m => m.DevicePublicKey.AsSpan().SequenceEqual(list.PinnedRoot))?.Label ?? "Another device";
            throw new IOException($"{first} is now the main device in the hive, but this device hasn't connected to it since. Once they connect, you can add new devices from here again.");
        }
        var began = list.Current!;
        var host = new PairingHost(crypto, mine, list);
        var invite = host.CreateInvite(InviteLasts, record.Tracker, SwarmRole.Coordinator); // no second owner: a new device would refuse the list it signs (Swarm 0.3.16)
        var stop = _inviting = new CancellationTokenSource();
        Change(change: () => _invite = new(Invitation.Link(invite), DateTimeOffset.FromUnixTimeMilliseconds(invite.ExpiresAtUnixMs)));
        _ = ListenAsync();

        async Task<(HiveMember, HiveRecord, RegistryVerifier)> NowAsync()
        {
            HiveMember member;
            HiveRecord record;
            await _turn.WaitAsync(); // it may be on its way in: then there is nobody yet who could invite
            try { (member, record) = Mine(); }
            finally { _turn.Release(); }
            return (member, record, await new HiveMembership(mine, record.Root, record.HiveId, member.Registry!.ToWire(), record.Tracker) { TrustState = member.ExportTrustState() }.VerifierAsync(crypto));
        }

        async Task ListenAsync()
        {
            PairingResult result;
            try { result = await host.ListenAsync(invite, CompareAsync, Connections(record.Tracker), cancellationToken: stop.Token, useTrackerTurn: true); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { result = new(PairingOutcome.ChannelClosed, ex.Message, null, null); }
            if (stop.IsCancellationRequested) return;
            log($"hive: the invitation ended with {result.Outcome} ({result.Detail})");
            var name = _invite?.Name ?? "The device";
            if (result.Succeeded) await LetInAsync(member, began, list.Current!);
            Change(Sentence(result.Outcome, name), !result.Succeeded, () => _invite = null);
        }

        async Task<bool> CompareAsync(PairingPrompt prompt)
        {
            var answer = _same = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Quietly(() => _invite = _invite! with { Name = Named(prompt.Label), Code = prompt.ShortCode });
            return await answer.Task.WaitAsync(stop.Token);
        }

        static string Sentence(PairingOutcome outcome, string name) => outcome switch
        {
            PairingOutcome.Enrolled => $"{name} is now in the hive.",
            PairingOutcome.Declined => $"{name} wasn't added.",
            PairingOutcome.Timeout or PairingOutcome.TokenExpired => "The invitation has expired. Nothing was changed.",
            PairingOutcome.ChannelClosed or PairingOutcome.PeerRejected => $"{name} disconnected. Nothing was changed.",
            _ => $"That didn't work ({outcome}). Nothing was changed.",
        };
    }

    public Task AnswerAsync(bool same)
    {
        _same?.TrySetResult(same);
        return Task.CompletedTask;
    }

    public Task StopInvitingAsync()
    {
        if (_inviting is { } inviting)
        {
            _inviting = null;
            inviting.Cancel();
            if (_invite is not null) Change(change: () => _invite = null);
        }
        return Task.CompletedTask;
    }

    public async Task JoinAsync(string link, string name)
    {
        var invite = Invitation.Read(link) ?? throw new IOException("This isn't an invitation link. Copy the whole link from the other device.");
        if (_record is not null) throw new IOException("This device is already in a hive. Leave that one first.");
        if (_joining is not null) return;
        var stop = _joining = new CancellationTokenSource();
        var mine = await KeyAsync();
        Change(change: () => _join = new());
        _ = EnterByInviteAsync();

        async Task EnterByInviteAsync()
        {
            var (said, wrong) = ((string?)null, true);
            try
            {
                var (result, list) = await PairingGuest.JoinViaTrackerAsync(crypto, invite, mine, Named(name), code => Quietly(() => _join = new(code)), Connections(invite.TrackerUrl!), cancellationToken: stop.Token, useTrackerTurn: true);
                log($"hive: joining ended with {result.Outcome} ({result.Detail})");
                if (result.Succeeded && list?.Current is { } current)
                {
                    await _turn.WaitAsync();
                    try
                    {
                        var record = new HiveRecord(list.HiveId, list.PinnedRoot, current.ToWire(), invite.TrackerUrl!, list.ExportTrustState());
                        await records.WriteAsync(record);
                        await EnterAsync(record);
                    }
                    finally { _turn.Release(); }
                    (said, wrong) = ("This device is now in the hive.", false);
                }
                else said = result.Outcome switch
                {
                    PairingOutcome.TokenExpired => "The invitation has expired. Create a new one.",
                    PairingOutcome.TokenUsed or PairingOutcome.BadTokenProof => "This invitation has already been used. Create a new one.",
                    PairingOutcome.Timeout => "Couldn't find the other device, or the number wasn't confirmed there. Is the invitation still on its screen?",
                    PairingOutcome.PeerRejected or PairingOutcome.Declined => "The other device declined. Nothing was changed.",
                    PairingOutcome.ChannelClosed => "The other device disconnected. Nothing was changed.",
                    _ => $"That didn't work ({result.Outcome}). Nothing was changed.",
                };
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { wrong = false; }
            catch (Exception ex) { log($"hive: joining failed: {ex}"); said = "That didn't work: " + ex.Message; }
            _joining = null;
            Change(said, wrong, () => _join = null);
        }
    }

    public Task StopJoiningAsync()
    {
        _joining?.Cancel();
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string id) => SignOnTopAsync(async (member, record, list, mine) =>
    {
        if (list.Members.FirstOrDefault(m => Id(m.DevicePublicKey) == id) is not { } gone) return;
        if (IsMe(gone.DevicePublicKey)) throw new IOException("You can't remove the device you're using. Use Leave the hive instead.");
        if (Id(member.PinnedRoot) == id) await TakeOverAsync(member, record, mine, list); // whoever began the hive may always sign, also when it is not on the list any more: a stolen device could let itself in again
        await NoteAsync(new(await SignAsync(member, mine, record, list, [.. list.Members.Where(m => m != gone)], [.. list.Owners.Where(o => Id(o.OwnerPublicKey) != id)]), Removed: id));
        await KeepAsync(r => r with { Offers = r.Offers?.Where(o => o.Key != id).ToDictionary() });
        Change($"{gone.Label} is no longer in the hive.");
    });

    public Task MakeOwnerAsync(string id) => SignOnTopAsync(async (member, record, list, mine) =>
    {
        if (list.Members.FirstOrDefault(m => Id(m.DevicePublicKey) == id) is not { } chosen || list.IsActiveOwner(chosen.DevicePublicKey)) return;
        await NoteAsync(new(await SignAsync(member, mine, record, list, list.Members, [.. list.Owners, Promoted(chosen)]), MadeOwner: id));
        Change($"{chosen.Label} can now add and remove devices too.");
    });

    /// <summary>Changes the list of devices. Another owner's list can come while the new one is being signed. Nobody has done anything wrong then: the change is made on top of that one.</summary>
    async Task SignOnTopAsync(Func<HiveMember, HiveRecord, SwarmRegistry, SwarmKey, Task> change)
    {
        await StopInvitingAsync(); // it would go on from the list as it was
        await _turn.WaitAsync();
        try
        {
            for (var tries = 0; ; tries++)
            {
                var (member, record) = Mine();
                try { await change(member, record, member.Registry!, await KeyAsync()); return; }
                catch (OlderListException ex) when (tries < 5) { log($"hive: {ex.Message} Once more."); }
            }
        }
        finally { _turn.Release(); }
    }

    /// <summary>Another list has come since the one that was to be changed.</summary>
    sealed class OlderListException(string message) : IOException(message);

    public async Task SettleAsync(string id)
    {
        string said;
        await _turn.WaitAsync();
        try
        {
            if (_member is not { Conflict: { } conflict } member) return;
            if (new[] { conflict.Accepted, conflict.Rival }.FirstOrDefault(r => Id(r.NewRoot) == id) is not { } chosen) throw new IOException("That device isn't one of the two.");
            var name = Claims(member.Registry)!.Find(c => c.Id == id)!.Name ?? "The other device";
            try { await member.ResolveConflictAsync(chosen); }
            catch (InvalidOperationException ex) { throw new IOException($"This can't be resolved here. Leave the hive on this device, then invite it again. ({ex.Message})", ex); }
            await KeepAsync(r => r with { Trust = member.ExportTrustState() }); // the library saves it a moment later, and not at all if the app is closed before: the user would be asked again
            // The list falls back to the one before the two parted when it is the other one that counts. What was changed here since then is made again on top of that one's.
            if (member.Registry?.Seq is { } common) await KeepAsync(r => (r.Changes ?? []).Exists(c => c.List > common) ? r with { Lost = [.. r.Lost ?? [], .. r.Changes!.Where(c => c.List > common)], Changes = r.Changes!.Where(c => c.List <= common).ToList() } : r);
            log($"hive: the user has chosen {name} for the first place");
            Change(said = IsMe(chosen.NewRoot) ? "This device is now the main device in the hive." : $"{name} is now the main device in the hive.");
        }
        finally { _turn.Release(); }
        if (_record?.Lost is not null && _member is { } now) await ChangeAgainAsync(now, said);
    }

    static SwarmOwner Promoted(SwarmMember chosen) => new(chosen.DevicePublicKey, chosen.Label, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    /// <summary>An invitation has signed its own list, on top of the one that was there when it began. If another owner has changed the hive since, the new device is let in on top of that.</summary>
    async Task LetInAsync(HiveMember member, SwarmRegistry began, SwarmRegistry signed)
    {
        var counts = true;
        await _turn.WaitAsync();
        try
        {
            var known = began.Members.Select(m => Id(m.DevicePublicKey)).ToHashSet();
            if (signed.Members.FirstOrDefault(m => !known.Contains(Id(m.DevicePublicKey))) is not { } added) return;
            counts = Same(member.Registry, began) && await member.AcceptRegistryAsync(signed.ToWire()) == RegistryDecision.Accepted;
            if (counts) await NoteAsync(new(signed.Seq, Added: added));
            else await KeepAsync(r => r with { Lost = [.. r.Lost ?? [], new(signed.Seq, Added: added)] }); // the hive has changed while the invitation was open
        }
        finally { _turn.Release(); }
        if (!counts) await ChangeAgainAsync(member);
    }

    /// <summary>In case it does not count in the end (<see cref="LostAsync"/>). The library looks back 32 lists, too.</summary>
    Task NoteAsync(HiveChange change) => KeepAsync(r => r with { Changes = [.. (r.Changes ?? []).TakeLast(31), change] });

    /// <summary>
    /// Two owners have changed the hive while they could not reach each other, and only one list can count. If it is not the one that was changed here, this device makes its changes
    /// again on top of the other one: otherwise a device that was removed would be back, and nobody would notice.
    /// </summary>
    async Task LostAsync(HiveMember member, RegistryFork fork)
    {
        log($"hive: two owners have changed the hive while they were apart, after list {fork.LastCommonSeq?.ToString() ?? "(not known)"}. {(fork.WasCurrent ? "What was changed here does not count" : "What was changed here counts")}.");
        if (!fork.WasCurrent) return;
        await _turn.WaitAsync(); // a change that is being signed is written down first
        try
        {
            var common = fork.LastCommonSeq;
            if (common is null && _record?.Changes is { Count: > 0 }) Change("Two devices changed the hive while they were disconnected from each other, so changes made here may be lost. Please check the list of devices.", wrong: true);
            await KeepAsync(r => r with { Lost = [.. r.Lost ?? [], .. (r.Changes ?? []).Where(c => c.List > common)], Changes = common is null ? r.Changes : r.Changes?.Where(c => c.List <= common).ToList() }); // first of all: this is told only once
        }
        finally { _turn.Release(); }
        await ChangeAgainAsync(member);
    }

    /// <param name="settled">What the user has just been told, if they have chosen between two owners. It is not replaced by what follows from it.</param>
    async Task ChangeAgainAsync(HiveMember member, string? settled = null)
    {
        await _turn.WaitAsync();
        try
        {
            for (var tries = 0; ; tries++)
            {
                if (_member != member || _record is not { Lost: { } lost } record) return;
                var (list, mine, done) = (member.Registry!, await KeyAsync(), new List<HiveChange>());
                if (!Owns(list))
                {
                    await KeepAsync(r => r with { Lost = null });
                    if (lost.Count > 0) Change("Another owner changed the hive in the meantime, and this device is no longer an owner. The changes made here weren't applied.", wrong: true);
                    return;
                }
                var (members, owners, names) = (list.Members.ToList(), list.Owners.ToList(), new List<string>());
                foreach (var change in lost)
                {
                    if (change.Removed is { } id && members.Find(m => Id(m.DevicePublicKey) == id) is { } gone && !IsMe(gone.DevicePublicKey))
                    {
                        if (Id(member.PinnedRoot) == id) await TakeOverAsync(member, record, mine, list);
                        members.Remove(gone);
                        owners.RemoveAll(o => Id(o.OwnerPublicKey) == id);
                        names.Add($"{gone.Label} was removed");
                    }
                    else if (change.Added is { } added && !list.IsRevoked(added.DevicePublicKey) && !members.Exists(m => m.DevicePublicKey.AsSpan().SequenceEqual(added.DevicePublicKey)))
                    {
                        members.Add(added);
                        names.Add($"{added.Label} was added");
                    }
                    else if (members.Find(m => Id(m.DevicePublicKey) == change.MadeOwner) is { } chosen && !owners.Exists(o => o.OwnerPublicKey.AsSpan().SequenceEqual(chosen.DevicePublicKey)))
                    {
                        owners.Add(Promoted(chosen));
                        names.Add($"{chosen.Label} was made an owner");
                    }
                    else continue; // the other owner has done the same, or something that rules it out
                    done.Add(change);
                }
                try
                {
                    // The other list may say all of it already. Whoever has the first place signs all the same: a new device can check only what comes from there, so before that no other owner could let one in.
                    var number = done.Count > 0 || IsMe(member.PinnedRoot) && !IsMe(list.Signer) ? await SignAsync(member, mine, record, list, members, owners) : 0;
                    await KeepAsync(r => r with { Lost = null, Changes = [.. (r.Changes ?? []).Concat(done.Select(c => c with { List = number })).TakeLast(32)] });
                    if (done.Count > 0) Change($"{(settled is null ? "Another owner has changed the hive at the same time, so this was done again" : settled + " What was changed here before was done again")}: {string.Join(", ", names)}.");
                    return;
                }
                catch (IOException ex) when (tries < 5) { log($"hive: {ex.Message} Once more."); } // another list has come meanwhile
            }
        }
        catch (Exception ex) { log($"hive: what was changed here could not be done again: {ex.Message}"); } // it is tried again with the next start
        finally { _turn.Release(); }
    }

    static bool Same(SwarmRegistry? one, SwarmRegistry other) => one?.Seq == other.Seq && one.ToWire().AsSpan().SequenceEqual(other.ToWire());

    /// <returns>The number of the new list.</returns>
    static async Task<ulong> SignAsync(HiveMember member, SwarmKey mine, HiveRecord record, SwarmRegistry list, IReadOnlyList<SwarmMember> members, IReadOnlyList<SwarmOwner> owners)
    {
        var next = await SwarmRegistry.CreateSignedAsync(mine, record.HiveId, list.Seq + 1, members, owners, list.Revocations);
        if (!Same(member.Registry, list)) throw new OlderListException("The list of devices changed in the meantime."); // of two lists with one number only one counts, and it can be this one: what the other owner has changed would be gone
        var decision = await member.AcceptRegistryAsync(next.ToWire());
        if (decision == RegistryDecision.NotNewer) throw new OlderListException("The list of devices changed in the meantime.");
        return decision == RegistryDecision.Accepted ? next.Seq : throw new IOException($"Couldn't change the list of devices ({decision}).");
    }

    /// <summary>This device takes the place of the one that began the hive. What that one signs from now on counts no more.</summary>
    async Task TakeOverAsync(HiveMember member, HiveRecord record, SwarmKey mine, SwarmRegistry list)
    {
        var known = await new HiveMembership(mine, record.Root, record.HiveId, list.ToWire(), record.Tracker) { TrustState = member.ExportTrustState() }.VerifierAsync(crypto);
        var takeover = await RootRotation.CreateTakeoverAsync(mine, record.HiveId, member.PinnedRoot, known.RootRotationSeq + 1, list.Seq);
        if (await member.AcceptRootRotationAsync(takeover.ToWire()) is var decision and not RegistryDecision.Accepted) throw new IOException($"This device couldn't become the main device ({decision}).");
        log("hive: this device has taken the place of the one that began it");
    }

    (HiveMember, HiveRecord) Mine()
    {
        lock (_lock)
        {
            if (_member is not { } member || _record is not { } record) throw new IOException("This device isn't in a hive.");
            if (!Owns(member.Registry)) throw new IOException("Only an owner of the hive can do that.");
            if (member.Conflict is not null) throw new IOException("Two devices are both acting as the main device of the hive. Choose one of them first.");
            return (member, record);
        }
    }

    // ------------------------------------------------------------------ models

    public async Task LendAsync(bool lends)
    {
        await KeepAsync(r => r with { Lends = lends });
        OfferChanged();
    }

    public async Task LendAssistantsAsync(bool lends)
    {
        await KeepAsync(r => r with { LendsAssistants = lends });
        OfferChanged();
    }

    public async Task TakeModelsAsync(bool takes)
    {
        await KeepAsync(r => r with { TakesModels = takes });
        OfferChanged();
    }

    /// <summary>A model or an assistant has come or gone here. Whoever does not say so is noticed all the same, a little later.</summary>
    public void OfferChanged() => Interlocked.Exchange(ref _offerChanged, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    async Task<DeviceOffer> OfferAsync()
    {
        var (all, state) = (await AllAsync(), State);
        if (!state.Lends) return new(all.Chip, false, []);
        if (!state.LendsAssistants) all = all with { Assistants = null, Looks = null };
        all = all with { Models = [.. all.Models.Where(m => !m.Private || all.Assistants?.Exists(a => a.Model == m.Name) == true)] }; // what an assistant has learned is lent with that assistant only
        all = all with { Doubtful = all.Doubtful?.FindAll(name => all.Models.Exists(m => m.Name == name)), Seeing = all.Seeing?.FindAll(name => all.Models.Exists(m => m.Name == name)) }; // and named nowhere else
        return state.TakesModels && all.Takes ? all : all with { Takes = false, Memory = 0, Coming = null };
    }

    /// <summary>
    /// Everything that this device could offer. One look serves all the others that ask in the same moment: it goes through folders.
    /// One that fails, as when the disk with the models is away, offers nothing until a later one succeeds.
    /// </summary>
    async Task<DeviceOffer> AllAsync()
    {
        var since = Volatile.Read(ref _offerChanged);
        await _looking.WaitAsync();
        try
        {
            if (_offer is not { } known || known.Since != since || Environment.TickCount64 - known.At > (known.Offer.Coming is { Count: > 0 } ? 1000 : 5000))
            {
                DeviceOffer offer;
                string? wrong = null;
                try
                {
                    offer = await lender.OfferAsync();
                    if (wire is null || lender.Maker is null) offer = offer with { Makes = null };
                    if (desk is not null) offer = offer with { Assistants = await desk.OfferAsync(offer), Looks = await desk.LooksAsync() };
                }
                catch (Exception ex) { (offer, wrong) = (new(null, false, []), ex.Message); }
                if (wrong is not null && wrong != _wrongLook) log($"hive: this device cannot say what it offers: {wrong}");
                _wrongLook = wrong;
                _offer = known = (since, Environment.TickCount64, offer);
            }
            return known.Offer;
        }
        finally { _looking.Release(); }
    }

    /// <summary>A device that belongs to the hive is connected.</summary>
    void Meet(SwarmSession session)
    {
        var one = new Neighbour(Id(session.PeerDevicePublicKey), session);
        var name = NameOf(one.Id);
        one.Files = wire is null ? null : new(session, wire);
        var binding = HiveSwarmBinding.ServeAndConnect(session, new Counter(name, lender, desk, one.Files, OfferAsync, () => Volatile.Read(ref _offerChanged).Task, log));
        binding.Host!.Allows = Counter.Knows;
        binding.Host.Served += served => { if (served.Refused) log($"hive: {name} asked for {served.Method} {served.Path}, which is not for other devices"); };
        one.Client = binding.Client!;
        Quietly(() => _near[one.Id] = one);
        log($"hive: {name} is here");
        _ = session.Closed.ContinueWith(reason =>
        {
            Quietly(() => { if (_near.GetValueOrDefault(one.Id) == one) _near.Remove(one.Id); });
            log($"hive: {name} has gone ({reason.Result}{(session.CloseDetail is { Length: > 0 } detail ? ", " + detail : "")})");
        }, TaskScheduler.Default);
        _ = ListenAsync(one, name);
        _ = WatchRouteAsync(one, name);
    }

    string NameOf(string id)
    {
        lock (_lock) return List()?.Members.FirstOrDefault(m => Id(m.DevicePublicKey) == id)?.Label ?? "A device";
    }

    /// <summary>Knows whether the connection is direct or goes through the hub, for as long as the other one is here. The addresses are nobody's business: they are neither shown nor logged.</summary>
    async Task WatchRouteAsync(Neighbour one, string name)
    {
        await Task.Yield(); // the session starts after Meet
        while (!one.Session.Closed.IsCompleted)
        {
            var known = true;
            try
            {
                var route = await one.Session.GetSelectedRouteAsync();
                known = route is not null;
                if (route is not null && route.IsRelayed != one.Relayed)
                {
                    Quietly(() => one.Relayed = route.IsRelayed);
                    log($"hive: the connection to {name} {(route.IsRelayed ? "goes through the server" : "is direct now")}");
                }
            }
            catch (Exception ex) { if (!one.Session.Closed.IsCompleted) log($"hive: how {name} is connected is unknown: {ex.Message}"); }
            await Task.WhenAny(one.Session.Closed, Task.Delay(known ? LooksAtRoutes : TimeSpan.FromSeconds(1)));
        }
    }

    /// <summary>Hears what the other one offers, for as long as it is here.</summary>
    async Task ListenAsync(Neighbour one, string name)
    {
        await Task.Yield(); // the session starts after Meet
        try
        {
            await one.Client.SendAsync("GET", HivePaths.Offer, null, frame =>
            {
                if (frame is not { T: "event", Data: { } data } || JsonSerializer.Deserialize(data, HiveJson.Default.DeviceOffer) is not { } offer) return;
                Quietly(() => one.Coming = offer.Coming); // that changes all the time, and is nothing to remember
                offer = offer with { Coming = null };
                if (JsonSerializer.Serialize(offer, HiveJson.Default.DeviceOffer) is var kept && kept == one.Kept) return;
                one.Kept = kept;
                _ = KeepAsync(r => r with { Offers = new(r.Offers ?? []) { [one.Id] = offer } });
            });
        }
        catch (HiveChannelClosedException) { }
        catch (Exception ex) { log($"hive: what {name} offers is unknown: {ex.Message}"); }
    }

    public async Task<string?> ChooseAsync(string model, IReadOnlyCollection<string> without, CancellationToken stop)
    {
        var ours = await AllAsync();
        var mine = without.Contains("") ? null : ours.Models.Find(m => m.Name == model);
        List<(string Id, ModelInfo Model)> there;
        while (true)
        {
            var state = State;
            var others = state.Devices.Where(d => !d.Me && !without.Contains(d.Id)).Select(d => (d.Id, d.Here, Model: d.Offer?.Models.Find(m => m.Name == model))).Where(d => d.Model is not null).ToList();
            there = [.. others.Where(d => d.Here).Select(d => (d.Id, d.Model!))];
            var left = _entered + (mine is null && there.Count == 0 ? FindingTakes : ChoosingWaits) - Environment.TickCount64;
            if (there.Count == others.Count || left <= 0) break;
            await AfterAsync(state.Version, TimeSpan.FromMilliseconds(left), stop);
            stop.ThrowIfCancellationRequested();
        }
        if (mine is not null) there.Insert(0, ("", mine));
        // An estimate forbids nothing, but as long as another device surely has room, that one is asked.
        if (there.FindAll(d => (d.Id.Length == 0 ? ours : State.Devices.Find(o => o.Id == d.Id)?.Offer)?.Doubtful?.Contains(model) != true) is { Count: > 0 } roomy) there = roomy;
        if (there.Count < 2) return there.Count == 0 ? null : there[0].Id;
        var work = await Task.WhenAll(there.Select(async d => (d.Id, Work: await WorkOfAsync(d.Id, stop))));
        var known = work.Where(d => d.Work is not null).Select(d => (d.Id, d.Work!)).ToList();
        var chosen = known.Count == 0 ? there[0].Id : HiveChoice.Of(model, there[0].Model.Bytes, known);
        log($"hive: {model} is answered by {Named(chosen)}: {string.Join(", ", work.Select(d => $"{Named(d.Id)} {(d.Work is not { } now ? "did not say how busy it is" : $"{(now.Speeds.TryGetValue(model, out var speed) ? $"{speed:0} tokens/s" : "not measured")}, {now.Waiting} waiting")}"))}");
        return chosen;

        string Named(string id) => id.Length == 0 ? "this device" : State.Devices.Find(d => d.Id == id)?.Name ?? "one that is gone";
    }

    async Task<DeviceWork?> WorkOfAsync(string device, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(WorkTakes);
        try
        {
            if (device.Length == 0) return await lender.WorkAsync().WaitAsync(limit.Token);
            DeviceWork? work = null;
            await AskAsync(device, "GET", HivePaths.Work, null, line => work = JsonSerializer.Deserialize(line, HiveJson.Default.DeviceWork), limit.Token).WaitAsync(limit.Token);
            return work is { Loaded: not null, Speeds: not null } ? work : null; // an older one does not know the question
        }
        catch (Exception ex) when (!stop.IsCancellationRequested && ex is OperationCanceledException or IOException or JsonException) { return null; }
    }

    public Task AskAsync(string device, string method, string path, string? body, Action<string> onLine, CancellationToken stop) =>
        RelayAsync(device, method, path, body, frame => { if (HiveLines.From(frame) is { } line) onLine(line); }, stop);

    /// <summary>The same, with the answer as it comes from there: for a program that expects it in its own form.</summary>
    /// <exception cref="IOException">With a sentence: it is not here, or it has gone meanwhile.</exception>
    public async Task RelayAsync(string device, string method, string path, string? body, Action<AiWireFrame> onFrame, CancellationToken stop)
    {
        var one = await FindAsync(device, stop);
        try { await one.Client.SendAsync(method, path, body, onFrame, stop); }
        catch (HiveChannelClosedException ex)
        {
            log($"hive: {NameOf(device)} went away during {path}: {ex.Message}");
            throw new IOException($"{NameOf(device)} disconnected, so the answer was cut off.");
        }
    }

    /// <summary>The connection to another device. It is waited for if this one has only just come back.</summary>
    async Task<Neighbour> FindAsync(string device, CancellationToken stop)
    {
        while (true)
        {
            var version = _version;
            lock (_lock) if (_near.GetValueOrDefault(device) is { } one) return one;
            var left = _entered + FindingTakes - Environment.TickCount64;
            if (left <= 0 || _record is null) throw new IOException($"{NameOf(device)} isn't connected. Open BrainSpawn there or choose another model.");
            await AfterAsync(version, TimeSpan.FromMilliseconds(left), stop);
            stop.ThrowIfCancellationRequested();
        }
    }

    public bool TakesFiles => wire is not null;

    /// <summary>Has things made by another device. What they are made from goes there, and the file comes back while it is being made.</summary>
    /// <param name="device">Its id.</param>
    public IMaker MakerOn(string device) => new Elsewhere(this, device, log);

    sealed class Elsewhere(HiveHome home, string device, Action<string> log) : IMaker
    {
        public async Task<Made> MakeAsync(Creation wish, IReadOnlyList<IPiece> sources, Func<IPiece, Task> write, JobReport report, CancellationToken stop)
        {
            if (sources.Any(s => s.Length > Creation.LargestSource)) throw new IOException("The source files are too large to send to another device.");
            report(0, wish.Work, "Looking for the other device");
            var one = await home.FindAsync(device, stop);
            var name = home.NameOf(device);
            if (one.Files is not { } files) throw new IOException($"{name} can't send files to this device.");
            var job = Guid.NewGuid();
            using var over = CancellationTokenSource.CreateLinkedTokenSource(stop);
            using var coming = files.Expect(job, 0, wish.LargestFile, write, failed: () =>
            {
                try { over.Cancel(); } // the disk is full, for example: then nobody there has to go on
                catch (ObjectDisposedException) { } // it was the last piece of something that is over already
            });
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            MakeLine? end = null;
            try
            {
                var body = JsonSerializer.Serialize(new(job, wish with { On = null, FileName = null }, [.. sources.Select(s => s.Length)]), HiveJson.Default.MakeWish);
                var asking = one.Client.SendAsync("POST", HivePaths.Make, body, frame =>
                {
                    if (HiveLines.From(frame) is not { } json || JsonSerializer.Deserialize(json, HiveJson.Default.MakeLine) is not { } line) return;
                    if (line.Ready) ready.TrySetResult();
                    else if (line.Error is not null || line.Made is not null) end = line;
                    else report(line.Done, line.Total, line.Doing);
                }, over.Token);
                if (sources.Count > 0 && await Task.WhenAny(ready.Task, asking) == ready.Task)
                    for (var i = 0; i < sources.Count; i++) await files.SendAsync(job, i + 1, sources[i], over.Token);
                await asking;
                over.Token.ThrowIfCancellationRequested();
                if (end is not { Made: { } made }) throw new IOException(end?.Error ?? $"{name} stopped it.");
                if (wish.Cast is not null && made.Cast is null) throw new IOException($"{name} has an older version of BrainSpawn, which knows only one voice at a time. Update it, or create this on another device.");
                await coming.WholeAsync(made.Bytes, over.Token); // the lines are quicker than the file
                return new(made, end.Start);
            }
            catch (OperationCanceledException) when (coming.Wrong is not null && !stop.IsCancellationRequested) { throw coming.Wrong; }
            catch (Exception ex) when (ex is HiveChannelClosedException or GoneException)
            {
                log($"hive: {name} went away while it made something: {ex.Message}");
                throw new IOException($"{name} disconnected, so it wasn't finished.");
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _over = true; // a start that waits for its turn does nothing any more
        await StopAsync();
    }
}
