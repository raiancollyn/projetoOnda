import { readdir, readFile, writeFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";

const root = fileURLToPath(new URL("..", import.meta.url));
const sourceDir = path.join(root, "tools", "home-css");
const target = path.join(root, "Components", "Pages", "Home.razor.css");
const header = `/* GERADO por tools/build-home-css.mjs a partir de tools/home-css/*.css.
   Edite os parciais e rode: npm run build:home-css */\n\n`;

const files = (await readdir(sourceDir))
    .filter((file) => file.endsWith(".css"))
    .sort();

let generated = header;
for (const file of files) {
    const text = (await readFile(path.join(sourceDir, file), "utf8"))
        .replace(/\r\n/g, "\n")
        .trimEnd();
    generated += `${text}\n\n`;
}

const normalize = (value) => value.replace(/\r\n/g, "\n").trimEnd() + "\n";

if (process.argv.includes("--check")) {
    const current = await readFile(target, "utf8");
    if (normalize(current) !== normalize(generated)) {
        console.error(
            "Home.razor.css está fora de sincronia. Rode: npm run build:home-css");
        process.exit(1);
    }

    console.log(`Home.razor.css em sincronia (${files.length} parciais).`);
    process.exit(0);
}

await writeFile(target, generated, "utf8");
console.log(`Home.razor.css gerado a partir de ${files.length} parciais.`);
