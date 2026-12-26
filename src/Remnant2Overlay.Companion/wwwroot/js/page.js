// Tells the app when it's on screen, so it can fetch new data then and leave the network alone in the background.
window.companionPage = {
    isShown: () => !document.hidden,
    onShown(app) {
        document.addEventListener("visibilitychange", () => {
            if (!document.hidden) app.invokeMethodAsync("CheckForNewDataAsync");
        });
    },
};
