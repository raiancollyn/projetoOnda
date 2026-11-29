// Applies the stored/system theme before the first paint to avoid a flash.
// Kept as an external file so the page can use a strict script-src CSP.
(() => {
    const key = "onda.theme";
    let stored = null;
    try {
        stored = localStorage.getItem(key);
    } catch {
        // Private mode or a blocked storage API: follow the system preference.
    }

    const preference = stored === "light" || stored === "dark" ? stored : "system";
    const systemDark = window.matchMedia
        && window.matchMedia("(prefers-color-scheme: dark)").matches;
    const theme = preference === "system"
        ? (systemDark ? "dark" : "light")
        : preference;

    document.documentElement.dataset.theme = theme;
    document.documentElement.dataset.themePreference = preference;
    document.documentElement.style.colorScheme = theme;

    const meta = document.querySelector('meta[name="theme-color"]');
    if (meta) {
        meta.setAttribute("content", theme === "dark" ? "#0c1916" : "#f7f3eb");
    }
})();
