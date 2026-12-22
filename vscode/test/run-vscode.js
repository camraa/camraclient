'use strict';
// Runs vscode-tests.js inside a real VS Code. VSCODE_BIN = use this one instead of downloading the latest.
const { runTests } = require('@vscode/test-electron');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'camra-code-'));
const project = path.join(dir, 'project');
fs.mkdirSync(project);
fs.writeFileSync(path.join(project, 'calc.js'), 'function add(a, b) {\n  return a - b;\n}\n\nmodule.exports = { add };\n');

runTests({
    vscodeExecutablePath: process.env.VSCODE_BIN || undefined,
    extensionDevelopmentPath: path.join(__dirname, '..'),
    extensionTestsPath: path.join(__dirname, 'vscode-tests.js'),
    launchArgs: [project, '--disable-extensions', '--disable-workspace-trust', '--user-data-dir', path.join(dir, 'user'), ...(process.platform === 'linux' ? ['--no-sandbox', '--disable-gpu'] : [])],
}).then(() => process.exit(0), (err) => { console.error(err.message); process.exit(1); });
