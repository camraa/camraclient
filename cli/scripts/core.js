'use strict';
// The agent is shared with the VS Code extension (vscode/lib). A package only holds its own folder,
// so `npm pack` copies these files into lib/core, then removes them. See lib/core.js.
const fs = require('node:fs');
const path = require('node:path');

const FILES = ['agent.js', 'api.js', 'tools.js', 'search-worker.js'];
const to = path.join(__dirname, '../lib/core');
fs.rmSync(to, { recursive: true, force: true });
if (process.argv[2] === 'copy') {
    fs.mkdirSync(to);
    for (const f of FILES) fs.copyFileSync(path.join(__dirname, '../../vscode/lib', f), path.join(to, f));
}
