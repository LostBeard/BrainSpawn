// How the page and every worker load the .NET runtime files (SpawnDev.SpawnJS.WebWorkers' SpawnJSBootHook). It has to be JavaScript: it runs
// before .NET exists. The runtime asks for its files with cache: 'force-cache', so an error the browser once stored for one of them (a host's
// 503 page during an outage) would fail every later visit, a hard reload included (dotnet/runtime#135090). A failed file is therefore asked
// for once more, past the cache.
export function configureBoot(builder, info) {
    return builder.withResourceLoader((type, name, defaultUri, integrity, behavior) => {
        // .NET wants URLs for JS modules and its configuration: the default path
        if (type === 'dotnetjs' || type === 'configuration' || type === 'manifest' || String(behavior || '').startsWith('js-module')) return undefined;
        const load = cache => fetch(defaultUri, { cache, integrity: integrity || undefined })
            .then(r => { if (!r.ok) throw new Error('HTTP ' + r.status); return r; });
        return load('force-cache').catch(e => {
            console.warn('[boot] ' + name + ' did not load (' + (e && e.message) + '): asking again, past the cache');
            return load('reload');
        });
    });
}
