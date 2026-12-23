'use strict';
// The agent shared with the VS Code extension: next to us once installed, in vscode/lib in the repository.
const fs = require('node:fs');
const path = require('node:path');

const packed = path.join(__dirname, 'core');
const dir = fs.existsSync(packed) ? packed : path.join(__dirname, '../../vscode/lib');
module.exports = { ...require(path.join(dir, 'api.js')), ...require(path.join(dir, 'agent.js')), ...require(path.join(dir, 'tools.js')) };
