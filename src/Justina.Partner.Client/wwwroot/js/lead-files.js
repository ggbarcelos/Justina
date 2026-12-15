document.addEventListener("click", event => {
    const button = event.target.closest(".pdf-choose");
    if (button) button.closest(".pdf-drop").querySelector("input[type=file]").click();
});

for (const name of ["dragover", "dragleave", "drop"]) {
    document.addEventListener(name, event => {
        const zone = event.target.closest(".pdf-drop");
        if (!zone) return;
        event.preventDefault();
        const input = zone.querySelector("input[type=file]");
        zone.classList.toggle("is-dragging", name === "dragover" && !input.disabled);
        if (name !== "drop" || input.disabled || !event.dataTransfer.files.length) return;
        input.files = event.dataTransfer.files;
        input.dispatchEvent(new Event("change", { bubbles: true }));
    });
}

window.justinaLeadFiles = {
    focusCrm() {
        document.getElementById("partner-lead-title")?.focus();
    }
};
