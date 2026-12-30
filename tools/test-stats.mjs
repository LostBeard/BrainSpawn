// Runs the tests of one project and keeps what they took, so that we see when something gets slower or faster.
//   node tools/test-stats.mjs Server                       all tests of tests/BrainSpawn.Server.Tests, as they are built
//   node tools/test-stats.mjs Web --filter ModelsTests     some of them
//   node tools/test-stats.mjs Server --release v0.3.8      the run that later versions are compared with
//   node tools/test-stats.mjs Server --from old.trx --commit 1234567    records a run of before
// Compares with the last run of the same tests on the same computer, and with the last release. Ends with 1 when a test failed, and with 3 when all passed but something got clearly slower.
// BRAINSPAWN_STATS is the folder of the records. Without it nothing is kept, and only the times are shown.
// A test reports a speed with a line of its output: [bench] Qwen3 0.6B, writing: 41.5 tokens/s
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawnSync, execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const args = process.argv.slice(2);
const project = args.shift();
const take = name => { const i = args.indexOf('--' + name); return i < 0 ? null : args.splice(i, 2)[1]; };
const [filter, release, from, note, commitOfFile] = ['filter', 'release', 'from', 'note', 'commit'].map(take);
if (!/^(Server|Web|Desktop)$/.test(project ?? '') || args.length) { console.error('Server, Web or Desktop, then --filter, --release, --note, or --from with --commit'); process.exit(2); }
if (from && !commitOfFile) { console.error('--from needs --commit: the version that was tested'); process.exit(2); }

const git = (...words) => execFileSync('git', words, { cwd: root, encoding: 'utf8' }).trim();
const real = !!process.env.BRAINSPAWN_TEST_MODELS;
const config = `${project}, ${filter ?? 'all'}, ${real ? 'with' : 'without'} real models${process.env.BRAINSPAWN_DEVICE ? ', ' + process.env.BRAINSPAWN_DEVICE : ''}${process.env.BRAINSPAWN_GPU ? ', chip: ' + process.env.BRAINSPAWN_GPU : ''}`;

const results = path.join(root, '_testresults'), name = `${project}-${Date.now()}-${process.pid}.trx`; // two runs can begin in the same millisecond
let file = from, exit = 0, commit = commitOfFile, dirty = false;
if (!from) {
    commit = git('rev-parse', '--short', 'HEAD');
    dirty = git('status', '--porcelain', '--untracked-files=no') !== '';
    const run = spawnSync('dotnet', ['test', `tests/BrainSpawn.${project}.Tests`, '--nologo', '--no-build', '--logger', `trx;LogFileName=${name}`, '--results-directory', results, ...(filter ? ['--filter', filter] : [])], { cwd: root, stdio: 'inherit' });
    exit = run.status ?? 1;
    file = path.join(results, name);
    if (!fs.existsSync(file)) { console.error('The tests left no results.'); process.exit(exit || 1); }
}

const text = s => s.replace(/&(lt|gt|quot|apos|amp|#x?[0-9a-f]+);/gi, (_, e) => ({ lt: '<', gt: '>', quot: '"', apos: "'", amp: '&' })[e] ?? String.fromCodePoint(/^#x/i.test(e) ? parseInt(e.slice(2), 16) : +e.slice(1)));
const trx = fs.readFileSync(file, 'utf8');
const attribute = (tag, which) => text(new RegExp(`\\s${which}="([^"]*)"`).exec(tag)?.[1] ?? '');
const tests = [], speeds = [];
for (const [, tag, body] of trx.matchAll(/<UnitTestResult\s([^>]*?)(?:\/>|>([\s\S]*?)<\/UnitTestResult>)/g)) {
    const [h, m, s] = (attribute(' ' + tag, 'duration') || '0:0:0').split(':').map(Number);
    tests.push({ name: attribute(' ' + tag, 'testName').replace(/^BrainSpawn\.\w+\.Tests\./, ''), status: { Passed: 'Pass', Failed: 'Fail' }[attribute(' ' + tag, 'outcome')] ?? 'Skip', ms: Math.round((h * 3600 + m * 60 + s) * 1000) });
    for (const [, what, value, unit] of text(/<StdOut>([\s\S]*?)<\/StdOut>/.exec(body ?? '')?.[1] ?? '').matchAll(/^\[bench\] (.+): ([\d.]+) (\S+)\s*$/gm)) speeds.push({ name: what, value: +value, unit });
}
if (!tests.length) { console.error('No test ran.'); process.exit(exit || 1); }
const crashed = /Test host process crashed/.test(trx); // also after the last test: then all of them can have passed
const times = /<Times\s[^>]*>/.exec(trx)[0], [start, finish] = ['start', 'finish'].map(w => new Date(attribute(times, w)));
const count = status => tests.filter(t => t.status === status).length;
const when = new Date(finish - finish.getTimezoneOffset() * 60_000).toISOString().slice(0, 19);
const machine = `${os.hostname()} (${os.cpus()[0].model.trim()}, ${Math.round(os.totalmem() / 2 ** 30)} GB)`;
const durations = `durations/BrainSpawn-${commit}-${config.replace(/[^\w]+/g, '-').slice(0, 80)}-${when.replace(/:/g, '')}.json`;
const record = {
    kind: 'test', when, repo: 'BrainSpawn', commit, dirty, ...(release ? { release } : {}), command: `${project}.Tests${filter ? ' ' + filter : ', all'}`, config, machine, env: {}, total_seconds: Math.round((finish - start) / 1000),
    passed: count('Pass'), failed: count('Fail'), skipped: count('Skip'), total: tests.length, failed_tests: tests.filter(t => t.status === 'Fail').map(t => t.name),
    slowest: tests.toSorted((a, b) => b.ms - a.ms).slice(0, 10).map(t => ({ name: t.name, seconds: +(t.ms / 1000).toFixed(1) })), durations_file: durations, ...(crashed ? { crashed } : {}), ...(note ? { note } : {}),
};

let slower = 0;
const stats = process.env.BRAINSPAWN_STATS;
console.log(`\n${config}, ${commit}${dirty ? ' with changes' : ''}: ${record.passed} passed, ${record.failed} failed, ${record.skipped} skipped, ${record.total_seconds} s`);
for (const t of record.failed_tests) console.log(`  FAILED ${t}`);
if (crashed) console.log('  CRASHED: the program that runs the tests broke down. Tests may be missing.');
for (const s of record.slowest.slice(0, 5)) console.log(`  ${s.seconds} s  ${s.name}`);
if (stats) {
    const log = path.join(stats, 'BrainSpawn.jsonl');
    const rows = (fs.existsSync(log) ? fs.readFileSync(log, 'utf8') : '').split('\n').filter(Boolean).flatMap(line => { try { return [JSON.parse(line)]; } catch { return []; } })
        .filter(r => !r.status && r.config === config && r.machine?.split(' ')[0] === os.hostname()).sort((a, b) => a.when < b.when ? -1 : 1).filter(r => r.when < when);
    const runs = rows.filter(r => r.kind === 'test' && r.total_seconds && r.durations_file && !r.failed);
    const [last, released] = [runs.at(-1), runs.filter(r => r.release).at(-1)];
    if (!last) console.log('Nothing to compare with yet.');
    for (const before of new Set([last, released].filter(Boolean))) compare(before, rows);
    fs.mkdirSync(path.join(stats, 'durations'), { recursive: true });
    fs.writeFileSync(path.join(stats, durations), JSON.stringify(tests));
    fs.appendFileSync(log, [record, ...speeds.map(s => ({ kind: 'bench', when, repo: 'BrainSpawn', commit, dirty, ...(release ? { release } : {}), config, machine, ...s }))].map(r => JSON.stringify(r) + '\n').join(''));
} else console.log('BRAINSPAWN_STATS is not set: this run is not kept.');
process.exit(exit || (record.failed || crashed ? 1 : slower ? 3 : 0));

/** A quarter more time for the same tests, or twice the time for one of them, has a cause that has to be found before a release. */
function compare(before, rows) {
    const then = path.join(stats, before.durations_file);
    if (!fs.existsSync(then)) { console.log(`The times of ${before.commit} are gone.`); return; }
    const old = new Map(JSON.parse(fs.readFileSync(then, 'utf8')).filter(t => t.status === 'Pass').map(t => [t.name, t.ms]));
    const both = tests.filter(t => t.status === 'Pass' && old.has(t.name));
    const [now, was] = [both.reduce((a, t) => a + t.ms, 0), both.reduce((a, t) => a + old.get(t.name), 0)];
    const percent = was ? Math.round((now / was - 1) * 100) : 0;
    console.log(`Against ${before.release ?? before.commit} of ${before.when.slice(0, 16)}: the ${both.length} tests of both took ${percent >= 0 ? '+' : ''}${percent} % (${(was / 1000).toFixed(0)} s, now ${(now / 1000).toFixed(0)} s)`);
    if (percent > 25) slower++;
    const changed = both.map(t => ({ ...t, was: old.get(t.name) })).filter(t => Math.max(t.ms, t.was) >= 2000);
    for (const t of changed.filter(t => t.ms > t.was * 2).sort((a, b) => b.ms - b.was - a.ms + a.was).slice(0, 10)) { slower++; console.log(`  SLOWER ${(t.was / 1000).toFixed(1)} s, now ${(t.ms / 1000).toFixed(1)} s  ${t.name}`); }
    for (const t of changed.filter(t => t.was > t.ms * 2).sort((a, b) => b.was - b.ms - a.was + a.ms).slice(0, 5)) console.log(`  faster ${(t.was / 1000).toFixed(1)} s, now ${(t.ms / 1000).toFixed(1)} s  ${t.name}`);
    for (const s of speeds) {
        const than = rows.filter(r => r.kind === 'bench' && r.name === s.name && r.unit === s.unit && r.when === before.when).at(-1);
        if (!than) continue;
        const rate = s.unit.endsWith('/s') ? s.value / than.value : than.value / s.value; // more tokens a second are better, more seconds are not
        if (rate < 0.8) slower++;
        console.log(`  ${rate < 0.8 ? 'SLOWER' : 'speed '} ${than.value}, now ${s.value} ${s.unit}  ${s.name}`);
    }
}
