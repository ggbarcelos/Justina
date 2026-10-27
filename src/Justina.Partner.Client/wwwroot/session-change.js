(() => {
    const channel = typeof BroadcastChannel === "undefined"
        ? null
        : new BroadcastChannel("justina-partner-session-v1");

    const getSafeLocalPath = () => {
        const candidate = `${window.location.pathname}${window.location.search}${window.location.hash}`;
        try {
            const target = new URL(candidate, window.location.origin);
            return target.origin === window.location.origin
                && target.pathname.startsWith("/")
                && !target.pathname.startsWith("//")
                && !target.pathname.includes("\\")
                ? `${target.pathname}${target.search}${target.hash}`
                : "/";
        } catch {
            return "/";
        }
    };

    channel?.addEventListener("message", event => {
        if (event.data?.change === "logout") {
            window.justinaPartnerPush?.acceptRemoteLogout?.();
            window.location.replace(`/login?returnUrl=${encodeURIComponent(getSafeLocalPath())}`);
        } else if (event.data?.change === "session-changed") {
            window.location.reload();
        }
    });

    window.justinaSessionChange = {
        publish(change) {
            if (change === "logout" || change === "session-changed") {
                channel?.postMessage({ change });
            }
        }
    };
})();
