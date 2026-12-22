'use strict';
const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const ROOT = path.join(__dirname, '..');
const read = (f) => fs.readFileSync(path.join(ROOT, f), 'utf8');
const json = (f) => JSON.parse(read(f));
const LANGS = ['fr', 'es', 'de', 'pt-br', 'it', 'zh-cn', 'ru'];
const holes = (s) => [...s.matchAll(/\{\d\}/g)].map((m) => m[0]).sort().join();

test('every text is translated in the 7 other languages, with the same {0}', () => {
    const code = ['extension.js', ...fs.readdirSync(path.join(ROOT, 'lib')).map((f) => 'lib/' + f)].map(read).join('\n');
    const used = [...new Set([...code.matchAll(/(?:\bt|l10n\.t)\('((?:[^'\\]|\\.)*)'/g)].map((m) => m[1]))].sort();
    assert.ok(used.length > 50);
    for (const lang of LANGS) {
        const b = json(`l10n/bundle.l10n.${lang}.json`);
        assert.deepEqual(Object.keys(b).sort(), used, lang);
        for (const k of used) assert.equal(holes(b[k]), holes(k), `${lang}: ${k}`);
    }
});

test('package.json texts exist in every language', () => {
    const used = [...new Set([...read('package.json').matchAll(/"%([\w.]+)%"/g)].map((m) => m[1]))].sort();
    for (const f of ['package.nls.json', ...LANGS.map((l) => `package.nls.${l}.json`)]) assert.deepEqual(Object.keys(json(f)).sort(), used, f);
});

test('a project cannot redirect the API key: addresses are not workspace settings', () => {
    const p = json('package.json').contributes.configuration.properties;
    assert.equal(p['camra.baseUrl'].scope, 'application');
    assert.equal(p['camra.siteUrl'].scope, 'application');
});

test('md.js is the same as in the desktop app', () => {
    assert.equal(read('media/md.js'), fs.readFileSync(path.join(ROOT, '../src/wwwroot/md.js'), 'utf8'), 'copy src/wwwroot/md.js to vscode/media/md.js');
});
