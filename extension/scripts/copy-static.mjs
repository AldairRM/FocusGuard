// Copia manifest, HTML e CSS para dist/ (o tsc só gera os .js).
import { cpSync } from "node:fs";

cpSync(new URL("../static/", import.meta.url), new URL("../dist/", import.meta.url), { recursive: true });
console.log("Arquivos estáticos copiados para dist/.");
