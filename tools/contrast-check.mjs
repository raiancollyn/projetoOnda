// Verificador de contraste (WCAG 2.1) das cores de texto do Onda.
// Uso: node tools/contrast-check.mjs
//
// Lê os tokens direto de wwwroot/app.css (:root, tema claro) e
// wwwroot/theme.css (html[data-theme="dark"]), então continua válido depois de
// qualquer ajuste de cor. As exigências seguem o nível AA: 4.5:1 para texto
// normal, que é o caso de `--ink-muted` (legendas pequenas).

import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const appCss = readFileSync(join(root, "wwwroot", "app.css"), "utf8");
const themeCss = readFileSync(join(root, "wwwroot", "theme.css"), "utf8");

/** Extrai as variáveis `--nome: valor;` de um seletor específico. */
function readTokens(source, selector) {
    const escaped = selector.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
    const match = source.match(new RegExp(`${escaped}\\s*\\{([\\s\\S]*?)\\}`));
    if (!match) {
        throw new Error(`Seletor não encontrado: ${selector}`);
    }

    const tokens = {};
    for (const line of match[1].matchAll(/(--[a-z0-9-]+)\s*:\s*([^;]+);/gi)) {
        tokens[line[1]] = line[2].trim();
    }
    return tokens;
}

const light = readTokens(appCss, ":root");
const darkSurface = readTokens(themeCss, 'html[data-theme="dark"] .home');
const darkBase = readTokens(themeCss, 'html[data-theme="dark"]');

// Fundos escuros são literais no CSS (não são tokens).
const darkBackgrounds = {
    cream: "#11231e",
    "cream-deep": "#0e1e19",
    forest: "#0c1916"
};

const lightBackgrounds = {
    cream: light["--cream"],
    paper: light["--paper"],
    "cream-deep": light["--cream-deep"]
};

const pairs = [];

for (const [backgroundName, background] of Object.entries(lightBackgrounds)) {
    pairs.push(["claro", "ink", light["--ink"], backgroundName, background, 4.5]);
    pairs.push(["claro", "ink-soft", light["--ink-soft"], backgroundName, background, 4.5]);
    pairs.push(["claro", "ink-muted", light["--ink-muted"], backgroundName, background, 4.5]);
}

pairs.push(["claro", "danger", light["--danger"], "cream", light["--cream"], 4.5]);
pairs.push(["claro", "danger", light["--danger"], "cream-deep", light["--cream-deep"], 4.5]);
pairs.push(["claro", "branco", "#ffffff", "danger-bg", light["--danger"], 4.5]);
pairs.push(["claro", "cream", light["--cream"], "forest", light["--forest"], 4.5]);
pairs.push(["claro", "accent-ink", "#14231f", "lime", light["--lime"], 4.5]);
pairs.push(["claro", "download-eyebrow", "#1f6b58", "cream", light["--cream"], 4.5]);

for (const [backgroundName, background] of Object.entries(darkBackgrounds)) {
    pairs.push(["escuro", "ink", darkSurface["--ink"], backgroundName, background, 4.5]);
    pairs.push(["escuro", "ink-soft", darkSurface["--ink-soft"], backgroundName, background, 4.5]);
    pairs.push(["escuro", "ink-muted", darkSurface["--ink-muted"], backgroundName, background, 4.5]);
    pairs.push(["escuro", "danger", darkBase["--danger"], backgroundName, background, 4.5]);
}

pairs.push(["escuro", "lime", light["--lime"], "cream", darkBackgrounds.cream, 4.5]);
pairs.push(["escuro", "teal", light["--teal"], "cream", darkBackgrounds.cream, 4.5]);
pairs.push(["escuro", "coral", light["--coral"], "cream", darkBackgrounds.cream, 4.5]);
pairs.push(["escuro", "danger-ink", "#14231f", "danger-bg", darkBase["--danger"], 4.5]);

function parseColor(value) {
    const hex = value.match(/^#([0-9a-f]{6})$/i) || value.match(/^#([0-9a-f]{3})$/i);
    if (hex) {
        const digits = hex[1].length === 3
            ? hex[1].split("").map((digit) => digit + digit).join("")
            : hex[1];
        const number = Number.parseInt(digits, 16);
        return { r: (number >> 16) & 255, g: (number >> 8) & 255, b: number & 255, a: 1 };
    }

    const rgba = value.match(/^rgba?\(\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)\s*(?:,\s*([\d.]+)\s*)?\)$/i);
    if (rgba) {
        return {
            r: Number(rgba[1]),
            g: Number(rgba[2]),
            b: Number(rgba[3]),
            a: rgba[4] === undefined ? 1 : Number(rgba[4])
        };
    }

    throw new Error(`Cor não suportada: ${value}`);
}

/** Compõe uma cor com alfa sobre um fundo opaco. */
function blend(foreground, background) {
    if (foreground.a >= 1) {
        return foreground;
    }

    return {
        r: foreground.r * foreground.a + background.r * (1 - foreground.a),
        g: foreground.g * foreground.a + background.g * (1 - foreground.a),
        b: foreground.b * foreground.a + background.b * (1 - foreground.a),
        a: 1
    };
}

function luminance(color) {
    const channel = (value) => {
        const scaled = value / 255;
        return scaled <= 0.03928 ? scaled / 12.92 : Math.pow((scaled + 0.055) / 1.055, 2.4);
    };

    return 0.2126 * channel(color.r) + 0.7152 * channel(color.g) + 0.0722 * channel(color.b);
}

function contrast(foreground, background) {
    const backgroundRgb = parseColor(background);
    const foregroundRgb = blend(parseColor(foreground), backgroundRgb);
    const lighter = Math.max(luminance(foregroundRgb), luminance(backgroundRgb));
    const darker = Math.min(luminance(foregroundRgb), luminance(backgroundRgb));
    return (lighter + 0.05) / (darker + 0.05);
}

let failures = 0;
console.log("tema     texto       fundo        razão   alvo   resultado");
console.log("----------------------------------------------------------");

for (const [theme, label, foreground, backgroundName, background, target] of pairs) {
    const ratio = contrast(foreground, background);
    const ok = ratio >= target;
    if (!ok) {
        failures += 1;
    }

    console.log(
        theme.padEnd(8),
        label.padEnd(11),
        backgroundName.padEnd(12),
        ratio.toFixed(2).padStart(5),
        target.toFixed(1).padStart(5),
        ok ? "ok" : "FALHA"
    );
}

console.log("----------------------------------------------------------");
if (failures > 0) {
    console.log(`${failures} par(es) abaixo do mínimo.`);
    process.exit(1);
}

console.log("Todos os pares passam no mínimo WCAG AA.");
