// Dependency-free source checks. ESLint would be a new dependency, so this
// script catches the mistakes that slip past the TypeScript compiler:
// focused or skipped-by-accident tests, debugger statements, stray
// console.log calls, disabled type checks and merge-conflict markers.
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('..', import.meta.url));
const folders = ['src', 'e2e'];
const extensions = /\.(ts|tsx|js|jsx|mjs)$/;

const rules = [
  { name: 'focused test', pattern: /\b(?:describe|it|test)\.only\s*\(/ },
  { name: 'debugger statement', pattern: /^\s*debugger\s*;?\s*$/ },
  { name: 'console.log', pattern: /\bconsole\.log\s*\(/ },
  { name: 'disabled type check', pattern: /@ts-(?:ignore|nocheck)\b/ },
  { name: 'merge-conflict marker', pattern: /^(?:<{7}|={7}|>{7})(?:\s|$)/ },
];

function* files(folder) {
  let entries;
  try {
    entries = readdirSync(folder);
  } catch {
    return;
  }
  for (const entry of entries) {
    if (entry === 'node_modules' || entry.startsWith('.')) continue;
    const path = join(folder, entry);
    if (statSync(path).isDirectory()) yield* files(path);
    else if (extensions.test(entry)) yield path;
  }
}

const problems = [];
for (const folder of folders) {
  for (const file of files(join(root, folder))) {
    const lines = readFileSync(file, 'utf8').split(/\r?\n/);
    lines.forEach((line, index) => {
      for (const rule of rules) {
        if (rule.pattern.test(line)) {
          problems.push(`${relative(root, file)}:${index + 1}  ${rule.name}: ${line.trim()}`);
        }
      }
    });
  }
}

if (problems.length > 0) {
  console.error(problems.join('\n'));
  console.error(`\n${problems.length} problem(s) found.`);
  process.exit(1);
}
console.info('lint: no problems found.');
