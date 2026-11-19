(() => {
    const api = '/api/v1';
    const pendingRevocationKey = 'justina.push.pending-revocation';
    const pendingRevocationCookie = '__Host-justina-push-pending-revocation';
    const withRevocationLock = action => navigator.locks?.request
        ? navigator.locks.request('justina-push-pending-revocation', action)
        : action();

    let memoryPendingRevocationMarker = null;
    let revocationHardBlocked = false;
    let remoteRevocationConfirmedInMemory = false;

    const readStorageMarker = storage => {
        try { return { readable: true, value: storage().getItem(pendingRevocationKey) }; }
        catch { return { readable: false, value: null }; }
    };

    const readCookieMarker = () => {
        try {
            const prefix = `${pendingRevocationCookie}=`;
            const pair = document.cookie.split(';').map(value => value.trim()).find(value => value.startsWith(prefix));
            return { readable: true, value: pair ? decodeURIComponent(pair.slice(prefix.length)) : null };
        } catch { return { readable: false, value: null }; }
    };

    const readPendingRevocation = () => {
        const local = readStorageMarker(() => window.localStorage);
        const session = readStorageMarker(() => window.sessionStorage);
        const cookie = readCookieMarker();
        const marker = memoryPendingRevocationMarker || local.value || session.value || cookie.value;
        if (marker) return { state: 'pending', marker, stores: { local, session, cookie } };
        if ((revocationHardBlocked || !local.readable || !session.readable || !cookie.readable)
            && !remoteRevocationConfirmedInMemory) {
            revocationHardBlocked = true;
            return { state: 'blocked', marker: null, stores: { local, session, cookie } };
        }
        return { state: 'absent', marker: null, stores: { local, session, cookie } };
    };

    const markPendingRevocation = () => {
        const existing = readPendingRevocation();
        if (existing.state !== 'absent') {
            const persisted = [existing.stores.local, existing.stores.session, existing.stores.cookie]
                .some(store => store.value === existing.marker && Boolean(existing.marker));
            return {
                marker: existing.marker,
                persisted,
                hardBlocked: existing.state === 'blocked'
            };
        }
        const marker = `${Date.now().toString(36)}-${crypto.randomUUID?.() || Math.random().toString(36).slice(2)}`;
        memoryPendingRevocationMarker = marker;
        remoteRevocationConfirmedInMemory = false;
        let persisted = false;
        try { window.localStorage.setItem(pendingRevocationKey, marker); persisted = true; } catch { /* use the next store */ }
        try { window.sessionStorage.setItem(pendingRevocationKey, marker); persisted = true; } catch { /* use the cookie fallback */ }
        try {
            document.cookie = `${pendingRevocationCookie}=${encodeURIComponent(marker)}; Max-Age=2592000; Path=/; Secure; SameSite=Strict`;
            if (readCookieMarker().value === marker) persisted = true;
        } catch { /* keep the in-memory fail-closed marker */ }
        revocationHardBlocked = !persisted;
        return { marker, persisted, hardBlocked: !persisted };
    };
    const state = {
        accountId: null,
        configurationAvailable: false,
        permission: typeof Notification === 'undefined' ? 'unsupported' : Notification.permission,
        nativeSubscription: false,
        activeSubscriptions: 0,
        ownSubscriptionId: null,
        preferences: [],
        message: '',
        level: 'info'
    };
    let pageCallback = null;
    let refreshInProgress = null;

    const publish = () => {
        if (pageCallback) {
            pageCallback.invokeMethodAsync('ReceivePushState', snapshot()).catch(() => {});
        }
    };

    const snapshot = () => ({
        supported: state.permission !== 'unsupported',
        permission: state.permission,
        configurationAvailable: state.configurationAvailable,
        nativeSubscription: state.nativeSubscription,
        activeSubscriptions: state.activeSubscriptions,
        preferences: state.preferences,
        message: state.message,
        level: state.level
    });

    const request = async (path, options = {}) => {
        const response = await fetch(`${api}${path}`, {
            ...options,
            cache: 'no-store',
            credentials: 'same-origin',
            mode: 'same-origin',
            headers: {
                Accept: 'application/json',
                ...(options.body ? { 'Content-Type': 'application/json' } : {}),
                ...(options.headers || {})
            }
        });
        if (!response.ok) {
            const error = new Error(`Request failed (${response.status}).`);
            error.status = response.status;
            throw error;
        }
        return response.status === 204 ? null : response.json();
    };

    const csrfToken = async () => {
        const result = await request('/auth/csrf');
        if (!result?.token) {
            throw new Error('O token de segurança não foi recebido.');
        }
        return result.token;
    };

    const mutate = async (path, method, body) => {
        const token = await csrfToken();
        return request(path, {
            method,
            headers: { 'X-CSRF-Token': token },
            ...(body === undefined ? {} : { body: JSON.stringify(body) })
        });
    };

    const readyRegistration = async () => {
        if (!('serviceWorker' in navigator) || !('PushManager' in window) || !window.isSecureContext) {
            throw new Error('Este navegador não oferece notificações push neste contexto.');
        }
        const registration = await navigator.serviceWorker.getRegistration();
        if (!registration?.active) {
            throw new Error('A instalação do aplicativo ainda não está pronta. Tente novamente em alguns segundos.');
        }
        return registration;
    };

    const closeNotifications = async () => {
        try {
            const registration = await navigator.serviceWorker?.getRegistration();
            if (!registration) return;
            const notifications = await registration.getNotifications();
            notifications.forEach(notification => notification.close());
        } catch {
            // Browser notification cleanup is best effort when the worker is unavailable.
        }
    };

    const unsubscribeNative = async () => {
        try {
            const registration = await navigator.serviceWorker?.getRegistration();
            if (!registration) return;
            const subscription = await registration.pushManager.getSubscription();
            if (subscription) {
                await subscription.unsubscribe();
            }
            state.nativeSubscription = false;
        } catch {
            // Continue logout even when the browser cannot reach its push manager.
        }
    };

    const updateFromServer = async () => {
        if (!state.accountId || !navigator.onLine) {
            state.message = navigator.onLine ? 'Entre novamente para consultar suas preferências.' : 'Sem conexão. O estado remoto das notificações ainda não foi confirmado.';
            state.level = 'warning';
            return;
        }

        const [configuration, subscriptions, preferences] = await Promise.all([
            request('/notifications/push/configuration'),
            request('/notifications/push/subscriptions'),
            request('/notifications/preferences')
        ]);
        state.configurationAvailable = configuration?.available === true
            && typeof configuration?.publicKey === 'string'
            && typeof configuration?.vapidKeyId === 'string';
        state.activeSubscriptions = Array.isArray(subscriptions)
            ? subscriptions.filter(item => item.state === 'active' && item.audience === 'internal').length
            : 0;
        state.preferences = Array.isArray(preferences)
            ? preferences.filter(item => item.channel === 'push')
            : [];

        try {
            const registration = await navigator.serviceWorker?.getRegistration();
            state.nativeSubscription = Boolean(await registration?.pushManager?.getSubscription());
        } catch {
            state.nativeSubscription = false;
        }

        state.permission = typeof Notification === 'undefined' ? 'unsupported' : Notification.permission;
        state.message = state.permission === 'denied'
            ? 'As notificações foram bloqueadas no navegador. Altere a permissão nas configurações do navegador se quiser ativá-las.'
            : !state.configurationAvailable
                ? 'O serviço de notificações não está configurado para esta área.'
                : state.nativeSubscription && state.activeSubscriptions > 0
                    ? 'Há notificações ativadas nesta conta. A associação do navegador só é criada após sua confirmação.'
                    : 'As notificações push são opcionais e independentes dos resumos offline.';
        state.level = state.permission === 'denied' || !state.configurationAvailable ? 'warning' : 'info';
    };

    const reconcile = async () => {
        if (refreshInProgress) {
            return refreshInProgress;
        }
        refreshInProgress = (async () => {
            try {
                await updateFromServer();
            } catch (error) {
                state.message = error.status === 401
                    ? 'Sua sessão terminou. Entre novamente para consultar as notificações.'
                    : 'Não foi possível atualizar o estado das notificações. Tente novamente quando estiver online.';
                state.level = 'error';
            }
            publish();
            return snapshot();
        })();
        try {
            return await refreshInProgress;
        } finally {
            refreshInProgress = null;
        }
    };

    const encodeBase64Url = value => {
        const bytes = new Uint8Array(value);
        let binary = '';
        bytes.forEach(byte => { binary += String.fromCharCode(byte); });
        return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/g, '');
    };

    const activate = async accountId => {
        if (!accountId || state.accountId !== accountId) {
            state.message = 'A sessão atual mudou. Atualize o painel antes de ativar notificações.';
            state.level = 'error';
            return snapshot();
        }
        if (typeof Notification === 'undefined' || !('PushManager' in window)) {
            state.permission = 'unsupported';
            state.message = 'Este navegador não oferece notificações push. Você ainda pode consultar o painel normalmente.';
            state.level = 'warning';
            publish();
            return snapshot();
        }
        if (Notification.permission === 'denied') {
            state.permission = 'denied';
            state.message = 'As notificações foram bloqueadas no navegador. Altere a permissão nas configurações do navegador se quiser ativá-las.';
            state.level = 'warning';
            publish();
            return snapshot();
        }

        try {
            const permission = Notification.permission === 'granted'
                ? 'granted'
                : await Notification.requestPermission();
            state.permission = permission;
            if (permission !== 'granted') {
                state.message = permission === 'denied'
                    ? 'As notificações foram bloqueadas no navegador. Altere a permissão nas configurações do navegador se quiser ativá-las.'
                    : 'A permissão não foi concedida. Você pode decidir novamente nas configurações do navegador.';
                state.level = 'warning';
                publish();
                return snapshot();
            }

            const configuration = await request('/notifications/push/configuration');
            if (!configuration?.available || !configuration.publicKey || !configuration.vapidKeyId) {
                state.configurationAvailable = false;
                state.message = 'O serviço de notificações não está configurado para esta área.';
                state.level = 'warning';
                publish();
                return snapshot();
            }

            const registration = await readyRegistration();
            let subscription = await registration.pushManager.getSubscription();
            if (!subscription) {
                const padding = '='.repeat((4 - (configuration.publicKey.length % 4)) % 4);
                const key = Uint8Array.from(atob(configuration.publicKey.replace(/-/g, '+').replace(/_/g, '/') + padding), character => character.charCodeAt(0));
                subscription = await registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: key });
            }

            const json = subscription.toJSON();
            if (!json.endpoint || !json.keys?.p256dh || !json.keys?.auth) {
                throw new Error('O navegador não retornou os dados necessários para a inscrição.');
            }
            const registered = await mutate('/notifications/push/subscriptions', 'PUT', {
                endpoint: json.endpoint,
                expirationTime: json.expirationTime ?? null,
                keys: { p256dh: json.keys.p256dh, auth: json.keys.auth },
                vapidKeyId: configuration.vapidKeyId
            });
            state.ownSubscriptionId = registered?.subscriptionId || null;
            await updateFromServer();
            state.message = 'Notificações push ativadas para esta conta e navegador.';
            state.level = 'success';
        } catch (error) {
            if (error.status === 409) {
                state.message = 'Este navegador está associado a outra conta. Saia da outra conta e ative novamente para confirmar a troca.';
            } else if (!navigator.onLine) {
                state.message = 'Sem conexão. A inscrição local pode existir, mas a associação remota não foi confirmada.';
            } else {
                state.message = error.message || 'Não foi possível ativar as notificações.';
            }
            state.level = 'error';
        }
        publish();
        return snapshot();
    };

    const deactivate = async accountId => {
        if (!accountId || state.accountId !== accountId) {
            state.message = 'A sessão atual mudou. Atualize o painel antes de alterar notificações.';
            state.level = 'error';
            return snapshot();
        }
        let remoteConfirmed = false;
        try {
            if (navigator.onLine) {
                const subscriptions = await request('/notifications/push/subscriptions');
                const active = Array.isArray(subscriptions)
                    ? subscriptions.filter(item => item.state === 'active' && item.audience === 'internal')
                    : [];
                for (const item of active) {
                    await mutate(`/notifications/push/subscriptions/${encodeURIComponent(item.id)}`, 'DELETE');
                }
                remoteConfirmed = true;
            }
        } catch {
            remoteConfirmed = false;
        }
        await unsubscribeNative();
        await closeNotifications();
        state.ownSubscriptionId = null;
        if (remoteConfirmed) {
            state.message = 'Inscrições push revogadas nesta conta e neste navegador.';
            state.level = 'success';
        } else {
            state.message = 'Inscrição local cancelada, mas a revogação remota não foi confirmada. Ela será revogada pelo servidor quando a sessão puder ser encerrada online.';
            state.level = 'warning';
        }
        await reconcile();
        state.message = remoteConfirmed
            ? 'Inscrições push revogadas nesta conta e neste navegador.'
            : 'Inscrição local cancelada, mas a revogação remota não foi confirmada. Ela será revogada pelo servidor quando a sessão puder ser encerrada online.';
        state.level = remoteConfirmed ? 'success' : 'warning';
        publish();
        return { ...snapshot(), remoteRevocationConfirmed: remoteConfirmed };
    };

    const updatePreference = async (accountId, preference) => {
        if (!accountId || state.accountId !== accountId) {
            throw new Error('A sessão atual mudou. Atualize o painel e tente novamente.');
        }
        const path = `/notifications/preferences/${encodeURIComponent(preference.eventType)}/push`;
        const result = await mutate(path, 'PUT', {
            isEnabled: preference.isEnabled,
            expectedVersion: preference.version ?? null
        });
        await reconcile();
        return result;
    };

    const disposePage = dotnet => {
        if (pageCallback === dotnet) {
            pageCallback = null;
        }
    };

    const endSession = async () => {
        const pending = markPendingRevocation();
        if (!pending.persisted) {
            state.message = 'Não foi possível salvar a revogação desta sessão neste navegador. Mantenha esta página aberta e conecte-se para confirmar a revogação antes de entrar em outra conta.';
            state.level = 'error';
            publish();
            return {
                remoteRevocationConfirmed: false,
                pendingRevocationMarker: pending.marker,
                pendingRevocationPersisted: false,
                hardBlocked: true
            };
        }
        await clearLocalPushSession();
        return {
            remoteRevocationConfirmed: false,
            pendingRevocationMarker: pending.marker,
            pendingRevocationPersisted: true,
            hardBlocked: false
        };
    };

    const clearLocalPushSession = () => {
        state.accountId = null;
        state.ownSubscriptionId = null;
        state.nativeSubscription = false;
        state.activeSubscriptions = 0;
        state.preferences = [];
        publish();
        return Promise.all([unsubscribeNative(), closeNotifications()]);
    };

    const clearPendingRevocation = expectedMarker => {
        const current = readPendingRevocation();
        const storedMarkers = [current.stores.local, current.stores.session, current.stores.cookie]
            .map(store => store.value)
            .filter(Boolean);
        if (typeof expectedMarker === 'string' && expectedMarker
            && (current.marker && current.marker !== expectedMarker
                || storedMarkers.some(marker => marker !== expectedMarker))) return false;
        if ((!expectedMarker || typeof expectedMarker !== 'string')
            && (current.marker || storedMarkers.length > 0)) return false;
        const stores = current.stores;
        try {
            if (stores.local.readable && stores.local.value === expectedMarker) window.localStorage.removeItem(pendingRevocationKey);
            if (stores.session.readable && stores.session.value === expectedMarker) window.sessionStorage.removeItem(pendingRevocationKey);
            if (stores.cookie.readable && stores.cookie.value === expectedMarker) {
                document.cookie = `${pendingRevocationCookie}=; Max-Age=0; Path=/; Secure; SameSite=Strict`;
            }
        } catch { return false; }
        memoryPendingRevocationMarker = null;
        revocationHardBlocked = false;
        remoteRevocationConfirmedInMemory = true;
        return true;
    };

    const confirmRemoteLogout = expectedMarker => {
        const marker = typeof expectedMarker === 'string' && expectedMarker
            ? expectedMarker
            : readPendingRevocation().marker;
        const cleared = marker ? clearPendingRevocation(marker) : clearPendingRevocation();
        if (!cleared) return false;
        void clearLocalPushSession();
        return true;
    };

    const acceptRemoteLogout = () => {
        const pending = readPendingRevocation();
        const cleared = pending.marker
            ? clearPendingRevocation(pending.marker)
            : clearPendingRevocation();
        if (!cleared) return false;
        void clearLocalPushSession();
        return true;
    };

    const retryPendingRevocation = () => withRevocationLock(async () => {
        const pending = readPendingRevocation();
        if (pending.state === 'absent') return true;
        if (!navigator.onLine) return false;
        try {
            const csrf = await request('/auth/csrf');
            if (!csrf?.token) return false;
            const response = await fetch(`${api}/auth/logout`, { method: 'POST', cache: 'no-store', credentials: 'same-origin', mode: 'same-origin', headers: { 'X-CSRF-Token': csrf.token } });
            if (response.status === 401) return clearPendingRevocation(pending.marker);
            if (!response.ok) return false;
            return clearPendingRevocation(pending.marker);
        } catch { return false; }
    });

    const takeOverSession = async () => {
        state.accountId = null;
        state.ownSubscriptionId = null;
        await unsubscribeNative();
        await closeNotifications();
        state.activeSubscriptions = 0;
        state.preferences = [];
        state.message = 'A sessão mudou. As notificações deste navegador foram encerradas; confirme novamente antes de ativá-las em outra conta.';
        state.level = 'warning';
        publish();
        return { remoteRevocationConfirmed: false };
    };

    window.justinaPush = {
        async setSession(accountId) {
            const nextAccountId = String(accountId || '');
            const pending = readPendingRevocation();
            if (pending.state !== 'absent') {
                state.message = 'A revogação da sessão anterior ainda não foi confirmada neste navegador.';
                state.level = 'error';
                publish();
                return snapshot();
            }
            if (state.accountId && state.accountId !== nextAccountId) {
                state.accountId = null;
                state.ownSubscriptionId = null;
                await unsubscribeNative();
                await closeNotifications();
                state.activeSubscriptions = 0;
                state.preferences = [];
            }
            state.accountId = nextAccountId || null;
            await reconcile();
            return snapshot();
        },
        async initialize(dotnet) {
            pageCallback = dotnet;
            return snapshot();
        },
        async activate() { return activate(state.accountId); },
        async deactivate() { return deactivate(state.accountId); },
        async updatePreference(preference) { return updatePreference(state.accountId, preference); },
        async reconcile() { return reconcile(); },
        endSession,
        confirmRemoteLogout,
        acceptRemoteLogout,
        retryPendingRevocation,
        takeOverSession,
        disposePage
    };

    window.addEventListener('online', () => { void reconcile(); });
    window.addEventListener('focus', () => { if (state.accountId) void reconcile(); });
    navigator.serviceWorker?.addEventListener('message', event => {
        if (event.data?.type === 'push-subscription-change' && state.accountId) {
            void reconcile().then(() => {
                state.message = 'A inscrição do navegador mudou. Se quiser continuar recebendo push, confirme novamente a ativação neste dispositivo.';
                state.level = 'warning';
                publish();
            });
        }
    });
})();
