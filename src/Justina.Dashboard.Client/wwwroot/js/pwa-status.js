// Dashboard PWA status and command guard. This script is served and cached only
// by the Dashboard origin; it never discovers or communicates with Partner.
(() => {
    let dotnet = null;
    let deferredInstallPrompt = null;
    let updateReady = false;
    let registration = null;

    const notifyStatus = () => dotnet?.invokeMethodAsync(
        'OnBrowserStatusChanged', navigator.onLine, !!deferredInstallPrompt, updateReady).catch(() => { });

    // Keep the user-gesture-gated install event even if Blazor has not started yet.
    window.addEventListener('beforeinstallprompt', event => {
        event.preventDefault();
        deferredInstallPrompt = event;
        notifyStatus();
    });

    function isAllowedOffline(target) {
        return target instanceof Element && !!target.closest('[data-pwa-allow-offline="true"]');
    }

    function blockOfflineCommand(event) {
        const target = event.target;
        if (navigator.onLine || isAllowedOffline(target)) {
            return;
        }

        const commandButton = target instanceof Element
            ? target.closest('button, input[type="submit"], input[type="image"]')
            : null;
        const form = event.type === 'submit' && target instanceof HTMLFormElement;
        if (!commandButton && !form) {
            return;
        }

        event.preventDefault();
        event.stopImmediatePropagation();
        dotnet?.invokeMethodAsync('OnOfflineCommandBlocked').catch(() => { });
    }

    async function inspectRegistration() {
        try {
            registration = await navigator.serviceWorker?.getRegistration(new URL('./', document.baseURI).href) ?? null;
            if (!registration) return;
            if (registration.waiting) updateReady = true;
            const observeInstallingWorker = worker => {
                if (!worker) return;
                const announceIfReady = () => {
                    if (worker.state === 'installed' && navigator.serviceWorker.controller) {
                        updateReady = true;
                        notifyStatus();
                    }
                };
                worker.addEventListener('statechange', announceIfReady);
                announceIfReady();
            };
            observeInstallingWorker(registration.installing);
            registration.addEventListener('updatefound', () => {
                observeInstallingWorker(registration.installing);
            });
            notifyStatus();
        } catch {
            dotnet?.invokeMethodAsync('OnInstallMessage',
                'Não foi possível consultar o estado de atualização. Recarregue o painel quando a conexão voltar.', true).catch(() => { });
        }
    }

    window.justinaPwaStatus = {
        initialize(reference) {
            dotnet = reference;
            document.addEventListener('click', blockOfflineCommand, true);
            document.addEventListener('submit', blockOfflineCommand, true);
            window.addEventListener('online', () => { notifyStatus(); });
            window.addEventListener('offline', () => { notifyStatus(); });
            window.addEventListener('appinstalled', () => {
                deferredInstallPrompt = null;
                dotnet?.invokeMethodAsync('OnInstallMessage', 'O Justina foi instalado neste dispositivo.', false).catch(() => { });
                notifyStatus();
            });
            notifyStatus();
            void inspectRegistration();
        },

        async install() {
            if (!deferredInstallPrompt) {
                await dotnet?.invokeMethodAsync('OnInstallMessage',
                    'Este navegador não oferece o botão automático. Abra o menu do navegador e escolha “Instalar app” ou “Adicionar à tela inicial”.', false);
                return;
            }
            const prompt = deferredInstallPrompt;
            deferredInstallPrompt = null;
            notifyStatus();
            await prompt.prompt();
            const result = await prompt.userChoice;
            await dotnet?.invokeMethodAsync('OnInstallMessage', result.outcome === 'accepted'
                ? 'Instalação iniciada.'
                : 'A instalação foi cancelada. Você pode iniciá-la pelo menu do navegador.', false);
        },

        async checkForUpdate() {
            if (!navigator.onLine) {
                await dotnet?.invokeMethodAsync('OnInstallMessage',
                    'Sem conexão: não foi possível verificar atualizações. Tente novamente quando estiver online.', true);
                return;
            }
            const activeRegistration = registration ?? await navigator.serviceWorker?.getRegistration(new URL('./', document.baseURI).href);
            if (!activeRegistration) {
                await dotnet?.invokeMethodAsync('OnInstallMessage',
                    'O navegador ainda não registrou o modo de instalação. Recarregue esta página e tente novamente.', true);
                return;
            }
            await activeRegistration.update();
            updateReady = !!activeRegistration.waiting;
            await dotnet?.invokeMethodAsync('OnInstallMessage', updateReady
                ? 'Uma atualização está pronta. Feche as abas do Justina para aplicá-la.'
                : 'O Justina está atualizado.', false);
            notifyStatus();
        }
    };
})();
