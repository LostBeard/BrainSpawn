using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace BrainSpawn.TestTools;

/// <summary>
/// Lets nobody use the tools who has not signed in, as the MCP specification wants it: OAuth 2.1 with PKCE, clients that register themselves, and tokens that are used once to get the next.
/// SIGNIN in its environment says how: "yes", "hidden" (a web page cannot read where, and has to know the usual place), "closed" (takes no new clients), "none" (says no more than 401) or "script" (its page is no website). LASTS: how many seconds a token is good.
/// What happens is written to the file DESK.
/// </summary>
static class Desk
{
    sealed record Asked(string Client, string Back, string Challenge);

    public static void MapDesk(this WebApplication app, string how)
    {
        var (clients, codes, tokens, refreshes) = (new ConcurrentDictionary<string, string>(), new ConcurrentDictionary<string, Asked>(), new ConcurrentDictionary<string, DateTimeOffset>(), new ConcurrentDictionary<string, string>());
        var lasts = int.TryParse(Environment.GetEnvironmentVariable("LASTS"), out var seconds) ? seconds : 3600;
        void Note(string line) { if (Environment.GetEnvironmentVariable("DESK") is { Length: > 0 } file) lock (clients) File.AppendAllText(file, line + "\n"); }
        static string Secret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        static string At(HttpContext context) => $"{context.Request.Scheme}://{context.Request.Host}";

        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/mcp") || context.Request.Headers.Authorization.ToString() is { Length: > 7 } shown && tokens.TryGetValue(shown[7..], out var until) && until > DateTimeOffset.UtcNow) { await next(); return; }
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            if (how != "none") context.Response.Headers.WWWAuthenticate = $"Bearer resource_metadata=\"{At(context)}/.well-known/oauth-protected-resource/mcp\"";
        });
        if (how == "none") return;

        app.MapGet("/.well-known/oauth-protected-resource/mcp", (HttpContext context) => Results.Json(new Dictionary<string, object> { ["resource"] = At(context) + "/mcp", ["authorization_servers"] = new[] { At(context) }, ["scopes_supported"] = new[] { "tools" } }));
        app.MapGet("/.well-known/oauth-authorization-server", (HttpContext context) =>
        {
            var says = new Dictionary<string, object>
            {
                ["issuer"] = At(context), ["authorization_endpoint"] = how == "script" ? "javascript:alert(document.domain)//" : At(context) + "/authorize", ["token_endpoint"] = At(context) + "/token",
                ["response_types_supported"] = new[] { "code" }, ["grant_types_supported"] = new[] { "authorization_code", "refresh_token" }, ["code_challenge_methods_supported"] = new[] { "S256" },
                ["token_endpoint_auth_methods_supported"] = new[] { "none" }, ["authorization_response_iss_parameter_supported"] = true,
            };
            if (how != "closed") says["registration_endpoint"] = At(context) + "/register";
            return Results.Json(says);
        });
        app.MapPost("/register", async (HttpContext context) =>
        {
            using var asked = await System.Text.Json.JsonDocument.ParseAsync(context.Request.Body);
            var (id, back) = (Secret(), asked.RootElement.GetProperty("redirect_uris")[0].GetString()!);
            clients[id] = back;
            Note($"registered {asked.RootElement.GetProperty("client_name")} for {back}");
            return Results.Json(new Dictionary<string, object> { ["client_id"] = id, ["redirect_uris"] = new[] { back }, ["token_endpoint_auth_method"] = "none" }, statusCode: StatusCodes.Status201Created);
        });
        app.MapGet("/authorize", (HttpContext context, string client_id, string redirect_uri, string state, string code_challenge, string code_challenge_method) =>
        {
            if (!clients.TryGetValue(client_id, out var back) || back != redirect_uri || code_challenge_method != "S256") return Results.BadRequest();
            var code = Secret();
            codes[code] = new(client_id, redirect_uri, code_challenge);
            string To(string answer) => WebUtility.HtmlEncode($"{redirect_uri}?{answer}&state={Uri.EscapeDataString(state)}&iss={Uri.EscapeDataString(At(context))}");
            return Results.Content($"<!DOCTYPE html><title>Desk</title><h1>May BrainSpawn use your shop?</h1><p><a id=\"agree\" href=\"{To("code=" + code)}\">Yes</a> <a id=\"refuse\" href=\"{To("error=access_denied")}\">No</a></p>", "text/html");
        });
        app.MapPost("/token", async (HttpContext context) =>
        {
            var form = await context.Request.ReadFormAsync();
            string client = form["client_id"].ToString();
            if (form["grant_type"] == "authorization_code")
            {
                if (!codes.TryRemove(form["code"].ToString(), out var asked) || asked.Client != client || asked.Back != form["redirect_uri"] || asked.Challenge != Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))).TrimEnd('=').Replace('+', '-').Replace('/', '_'))
                    return No();
                Note("signed in");
            }
            else if (form["grant_type"] != "refresh_token" || !refreshes.TryRemove(form["refresh_token"].ToString(), out var whose) || whose != client) return No();
            else Note("refreshed");
            var (token, refresh) = (Secret(), Secret());
            (tokens[token], refreshes[refresh]) = (DateTimeOffset.UtcNow.AddSeconds(lasts), client);
            return Results.Json(new Dictionary<string, object> { ["access_token"] = token, ["token_type"] = "Bearer", ["expires_in"] = lasts, ["refresh_token"] = refresh, ["scope"] = "tools" });

            IResult No() { Note("refused"); return Results.Json(new Dictionary<string, object> { ["error"] = "invalid_grant" }, statusCode: StatusCodes.Status400BadRequest); }
        });
    }
}
