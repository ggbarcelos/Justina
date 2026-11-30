// Published Dashboard shell worker. Only public shell assets listed by the
// build manifest are cached; authenticated and API traffic always uses network.
self.importScripts('./service-worker-assets.js');

const cachePrefix = 'justina-dashboard-shell-';
const cacheName = `${cachePrefix}${self.assetsManifest.version}`;
const scopeUrl = new URL(self.registration.scope);
const scopePath = scopeUrl.pathname.endsWith('/') ? scopeUrl.pathname : `${scopeUrl.pathname}/`;
const frameworkAssetPattern = /\.(?:wasm|dll|js|css|woff2?|blat|dat|png|ico)(?:\.br|\.gz)?$/i;
const shellAssetPaths = new Set([
    'index.html',
    'manifest.webmanifest',
    'session-change.js',
    'js/pwa-status.js',
    'js/push-subscriptions.js',
    'icon-192.png',
    'icon-512.png',
    'favicon.ico',
    'css/app.css',
    'Justina.Dashboard.Client.styles.css',
    '_content/Justina.Ui.Shared/justina-theme.css',
    'images/brand/logo-justina.png',
    'images/brand/icone-justina.png',
    'images/brand/icon-192.svg',
    'images/brand/icon-512.svg'
]);

function isSafeShellAsset(rawUrl) {
    let url;
    try {
        url = new URL(rawUrl, scopeUrl);
    } catch {
        return false;
    }

    const versionedStyles = url.pathname === new URL('Justina.Dashboard.Client.styles.css', scopeUrl).pathname
        && url.search === '?v=20261130-openrouter';
    if (url.origin !== self.location.origin || (url.search && !versionedStyles) || url.hash || !url.pathname.startsWith(scopePath)
        || /%(?:2f|5c|2e)/i.test(url.pathname)) {
        return false;
    }

    let relativePath;
    try {
        relativePath = decodeURIComponent(url.pathname.slice(scopePath.length));
    } catch {
        return false;
    }

    if (!relativePath || relativePath.includes('\\') || relativePath.split('/').some(segment => !segment || segment === '.' || segment === '..')) {
        return false;
    }

    if (shellAssetPaths.has(relativePath)) {
        return true;
    }

    if (relativePath.startsWith('_framework/')) {
        const frameworkPath = relativePath.slice('_framework/'.length);
        if (!frameworkPath || frameworkPath.includes('/') || frameworkPath === '.' || frameworkPath === '..') {
            return false;
        }

        // The boot configuration is needed for offline startup. No other JSON
        // or data files are cached, including application and API responses.
        return frameworkPath === 'blazor.boot.json' || frameworkAssetPattern.test(frameworkPath);
    }

    return false;
}

function getShellAssets() {
    return self.assetsManifest.assets
        .filter(asset => isSafeShellAsset(asset.url))
        .map(asset => new Request(new URL(asset.url, scopeUrl), {
            integrity: asset.hash,
            cache: 'no-cache',
            credentials: 'same-origin'
        }));
}

function isDashboardRoute(pathname) {
    let path;
    try {
        path = decodeURIComponent(pathname.slice(scopePath.length - 1));
    } catch {
        return false;
    }

    if (path.includes('\\') || path.split('/').some(segment => segment === '.' || segment === '..')) {
        return false;
    }

    return path === '/'
        || path === '/not-found'
        || path === '/attendances'
        || /^\/attendances\/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}(?:\/(?:minutes|pre-contract\/[0-9]+))?$/i.test(path)
        || path === '/leads/internal'
        || path === '/administration'
        || path === '/administration/templates'
        || path === '/notifications/preferences';
}

async function install() {
    const shellAssets = getShellAssets();
    if (!shellAssets.some(request => new URL(request.url).pathname === new URL('index.html', scopeUrl).pathname)) {
        shellAssets.push(new Request(new URL('index.html', scopeUrl), { cache: 'no-cache', credentials: 'same-origin' }));
    }

    const cache = await caches.open(cacheName);
    await cache.addAll(shellAssets);
}

async function activate() {
    const cacheKeys = await caches.keys();
    await Promise.all(cacheKeys
        .filter(key => key.startsWith(cachePrefix) && key !== cacheName)
        .map(key => caches.delete(key)));
    await self.clients.claim();
}

async function handleFetch(request) {
    const url = new URL(request.url);
    if (request.method !== 'GET' || url.origin !== self.location.origin) {
        return fetch(request);
    }

    if (request.mode === 'navigate' && isDashboardRoute(url.pathname)) {
        try {
            return await fetch(request);
        } catch (error) {
            const cache = await caches.open(cacheName);
            const shell = await cache.match(new URL('index.html', scopeUrl));
            if (shell) {
                return shell;
            }
            throw error;
        }
    }

    // The HTML shell is network-first. Keep its CSS in sync when a new
    // deployment is available, even while an older worker is still active.
    if (url.pathname === new URL('Justina.Dashboard.Client.styles.css', scopeUrl).pathname
        && (url.search === '' || url.search === '?v=20261130-openrouter')) {
        try {
            return await fetch(request, { cache: 'no-cache' });
        } catch (error) {
            const cache = await caches.open(cacheName);
            const cached = await cache.match(request, { ignoreSearch: true });
            if (cached) return cached;
            throw error;
        }
    }

    if (isSafeShellAsset(url.href)) {
        const cache = await caches.open(cacheName);
        const cached = await cache.match(request, { ignoreSearch: true });
        if (cached) {
            return cached;
        }
    }

    // This includes API/auth requests, downloads, private files, and unknown
    // paths. They never receive the app shell and are never cached here.
    return fetch(request);
}

self.addEventListener('install', event => event.waitUntil(install()));
self.addEventListener('activate', event => event.waitUntil(activate()));
self.addEventListener('fetch', event => event.respondWith(handleFetch(event.request)));

// T116 can extend these handlers. Keep push content generic and transient;
// notification payloads are never copied to Cache API, IndexedDB, or storage.
self.addEventListener('push', event => {
    let notificationId = null;
    try {
        const payload = event.data?.json();
        if (typeof payload?.notificationId === 'string' && /^[A-Za-z0-9_-]{1,128}$/.test(payload.notificationId)) {
            notificationId = payload.notificationId;
        }
    } catch {
        // Malformed or empty push payloads still produce a generic notice.
    }

    event.waitUntil(self.registration.showNotification('Justina', {
        body: 'Há uma atualização disponível. Abra o painel para consultar.',
        tag: notificationId ? `justina-dashboard-${notificationId}` : 'justina-dashboard-update',
        data: notificationId ? { notificationId } : {}
    }));
});

self.addEventListener('pushsubscriptionchange', event => {
    event.waitUntil((async () => {
        const clients = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
        clients
            .filter(client => {
                try {
                    const url = new URL(client.url);
                    return url.origin === self.location.origin && url.pathname.startsWith(scopePath);
                } catch {
                    return false;
                }
            })
            .forEach(client => client.postMessage({ type: 'push-subscription-change' }));
    })());
});

self.addEventListener('notificationclick', event => {
    event.notification.close();
    event.waitUntil((async () => {
        const notificationId = event.notification.data?.notificationId;
        const dashboardUrl = new URL(notificationId ? `notifications/open?notificationId=${encodeURIComponent(notificationId)}` : './', scopeUrl).href;
        const clients = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
        const dashboardClient = clients.find(client => new URL(client.url).origin === self.location.origin
            && new URL(client.url).pathname.startsWith(scopePath));
        if (dashboardClient) {
            try {
                await dashboardClient.navigate(dashboardUrl);
                await dashboardClient.focus();
                return;
            } catch {
                // Fall back to a fresh same-origin page, which validates the current session.
            }
        }
        await self.clients.openWindow(dashboardUrl);
    })());
});
