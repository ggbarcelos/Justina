// Partner PWA: cache only an explicit, same-origin static shell allowlist.
self.importScripts('./service-worker-assets.js');

const cacheNamePrefix = 'offline-cache-partner-';
const cacheName = `${cacheNamePrefix}${self.assetsManifest.version}`;
const scopeUrl = new URL(self.registration.scope);
const scopePath = scopeUrl.pathname.endsWith('/') ? scopeUrl.pathname : `${scopeUrl.pathname}/`;

self.addEventListener('install', event => event.waitUntil(onInstall()));
self.addEventListener('activate', event => event.waitUntil(onActivate()));
self.addEventListener('fetch', event => event.respondWith(onFetch(event)));
self.addEventListener('push', event => event.waitUntil(onPush(event)));
self.addEventListener('notificationclick', event => event.waitUntil(onNotificationClick(event)));
self.addEventListener('pushsubscriptionchange', event => event.waitUntil(notifySubscriptionChanged()));

function getScopeRelativePath(value) {
    let url;
    try {
        url = new URL(value, scopeUrl);
    } catch {
        return null;
    }

    if (url.origin !== self.location.origin || url.search || url.hash || !url.pathname.startsWith(scopePath)) {
        return null;
    }

    try {
        return decodeURIComponent(url.pathname.slice(scopePath.length));
    } catch {
        return null;
    }
}

function isAllowedShellAsset(value) {
    const path = getScopeRelativePath(value);
    if (path === null || path.includes('\\') || path.split('/').some(segment => segment === '.' || segment === '..')) {
        return false;
    }

    return path === 'index.html'
        || path === 'Justina.Partner.Client.styles.css'
        || path === '_content/Justina.Ui.Shared/justina-theme.css'
        || path === 'manifest.webmanifest'
        || path === 'session-change.js'
        || path === 'js/push-subscriptions.js'
        || path === 'js/lead-files.js'
        || path === 'js/pwa-status.js'
        || path === '_framework/blazor.boot.json'
        || /^_framework\/(?:[^/]+\/)*(?:[^/]+\.(?:dll|wasm|js|css|dat|blat))$/i.test(path)
        || /^css\/[^/]+\.css$/i.test(path)
        || /^fonts\/(?:[^/]+\/)*[^/]+\.(?:woff2?|ttf|otf)$/i.test(path)
        || /^images\/(?:[^/]+\/)*[^/]+\.(?:png|jpe?g|svg|gif|ico|webp)$/i.test(path)
        || /^icon-(?:192|512)\.png$/i.test(path);
}

const shellAssets = self.assetsManifest.assets
    .filter(asset => typeof asset.url === 'string' && isAllowedShellAsset(asset.url))
    .map(asset => ({
        url: new URL(asset.url, scopeUrl),
        hash: asset.hash
    }));
const shellAssetUrls = new Set(shellAssets.map(asset => asset.url.href));

function isSameOriginRequest(url) {
    return url.origin === self.location.origin && url.pathname.startsWith(scopePath);
}

function isExcludedNavigation(url) {
    const encodedPath = url.pathname.slice(scopePath.length);
    let path;
    try {
        path = decodeURIComponent(encodedPath).toLowerCase();
    } catch {
        return true;
    }

    if (path.includes('\\') || path.split('/').some(segment => segment === '.' || segment === '..')) {
        return true;
    }

    const firstSegment = path.split('/')[0];
    const networkOnlyRoots = new Set([
        'api', 'auth', 'login', 'logout', 'callback', 'callbacks', 'signin-oidc',
        'signout-callback-oidc', 'documents', 'document', 'downloads', 'download',
        'files', 'storage', 'private', '.well-known'
    ]);

    // Authentication, server-owned resources and file-like paths must never receive the app shell.
    return networkOnlyRoots.has(firstSegment) || /(?:^|\/)[^/]*\.[^/]+$/.test(path);
}

function isPartnerAppNavigation(request, url) {
    return request.method === 'GET'
        && request.mode === 'navigate'
        && isSameOriginRequest(url)
        && !isExcludedNavigation(url);
}

async function onInstall() {
    const assets = shellAssets.map(asset => new Request(asset.url.href, {
        integrity: asset.hash,
        cache: 'no-cache',
        credentials: 'same-origin'
    }));

    const cache = await caches.open(cacheName);
    await cache.addAll(assets);
}

async function onActivate() {
    const oldCacheNames = await caches.keys();
    await Promise.all(oldCacheNames
        .filter(name => name.startsWith(cacheNamePrefix) && name !== cacheName)
        .map(name => caches.delete(name)));
    await self.clients.claim();
}

async function onFetch(event) {
    const request = event.request;
    if (request.method !== 'GET') {
        return fetch(request);
    }

    let requestUrl;
    try {
        requestUrl = new URL(request.url);
    } catch {
        return fetch(request);
    }

    if (isPartnerAppNavigation(request, requestUrl)) {
        try {
            return await fetch(request);
        } catch {
            const cache = await caches.open(cacheName);
            const shellUrl = new URL('index.html', scopeUrl).href;
            const shell = await cache.match(shellUrl);
            if (shell) {
                return shell;
            }

            return Response.error();
        }
    }

    // Cache lookup is limited to exact URLs admitted by the shell allowlist during install.
    if (isSameOriginRequest(requestUrl) && shellAssetUrls.has(requestUrl.href)) {
        const cache = await caches.open(cacheName);
        const cached = await cache.match(request);
        if (cached) {
            return cached;
        }
    }

    // API/auth, cross-origin, files, and all other requests remain network-only.
    return fetch(request);
}

function getNotificationId(payload) {
    const value = payload?.notificationId;
    return typeof value === 'string' && /^[A-Za-z0-9_-]{1,128}$/.test(value)
        ? value
        : null;
}

async function onPush(event) {
    let payload = null;
    try {
        payload = event.data?.json() ?? null;
    } catch {
        // Invalid or absent data still produces a generic, non-sensitive notification.
    }

    const notificationId = getNotificationId(payload);
    await self.registration.showNotification('Justina', {
        body: 'Você tem uma atualização disponível.',
        tag: `justina-partner-${notificationId ?? 'update'}`,
        renotify: false,
        data: notificationId ? { notificationId } : {}
    });
}

async function onNotificationClick(event) {
    event.notification.close();

    const notificationId = getNotificationId(event.notification.data);
    const target = new URL('notifications/open', scopeUrl);
    if (notificationId) {
        target.searchParams.set('notificationId', notificationId);
    }

    const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
    for (const client of windows) {
        let clientUrl;
        try {
            clientUrl = new URL(client.url);
        } catch {
            continue;
        }

        if (clientUrl.origin !== self.location.origin || !clientUrl.pathname.startsWith(scopePath)) {
            continue;
        }

        const navigatedClient = await client.navigate(target.href);
        if (navigatedClient) {
            await navigatedClient.focus();
            return;
        }
    }

    await self.clients.openWindow(target.href);
}

async function notifySubscriptionChanged() {
    const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
    for (const client of windows) {
        try {
            const clientUrl = new URL(client.url);
            if (clientUrl.origin === self.location.origin && clientUrl.pathname.startsWith(scopePath)) {
                client.postMessage({ type: 'push-subscription-change' });
            }
        } catch {
            // Ignore malformed or non-Partner client URLs.
        }
    }
}
