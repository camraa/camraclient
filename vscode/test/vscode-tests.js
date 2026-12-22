'use strict';
// Runs inside VS Code (see run-vscode.js), with a fake CAMRA API: sign-in, chat, agent, approvals, undo, conversations.
const vscode = require('vscode');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const http = require('node:http');
const path = require('node:path');

const until = async (what, f) => {
    for (let i = 0; i < 200; i++) { const r = await f(); if (r) return r; await new Promise((r) => setTimeout(r, 50)); }
    throw new Error('Timeout: ' + what);
};
const call = (name, args) => ({ tool_calls: [{ index: 0, id: 'c' + Math.random(), function: { name, arguments: JSON.stringify(args) } }] });

exports.run = async () => {
    const script = [];   // next answers of the model
    const seen = [];
    const server = http.createServer(async (req, res) => {
        let raw = '';
        for await (const c of req) raw += c;
        const send = (code, o) => { res.writeHead(code, { 'Content-Type': 'application/json' }); res.end(JSON.stringify(o)); };
        if (req.url === '/api/app/link/start') return send(200, { code: 'c', user_code: 'WXYZ-4821', interval: 1, expires_in: 60, verify_url: 'https://camra.fr/app/link/?code=WXYZ-4821' });
        if (req.url === '/api/app/link/poll') return send(200, { status: 'approved', api_key: 'sk-test', user: { name: 'demo' } });
        if (req.headers.authorization !== 'Bearer sk-test') return send(401, { error: { message: 'bad key' } });
        if (req.url === '/v1/models') return send(200, { data: [{ id: 'camra-gpt' }, { id: 'camra-arion' }, { id: 'camra-beast' }] });
        if (req.url === '/v1/account') return send(200, { name: 'x', remaining_tokens: 0, camraTokens: { remaining: 1234567 } });
        seen.push(JSON.parse(raw));
        const next = script.shift();
        if (!next) return send(500, { error: { message: 'no answer planned' } });
        res.writeHead(200, { 'Content-Type': 'text/event-stream' });
        res.write(`data: ${JSON.stringify({ choices: [{ delta: next }] })}\n\n`);
        if (next.hang) return;   // never ends: for the Stop button
        res.end('data: [DONE]\n\n');
    });
    await new Promise((r) => server.listen(0, '127.0.0.1', r));
    const base = `http://127.0.0.1:${server.address().port}`;
    const opened = [];
    const openExternal = vscode.env.openExternal;
    Object.defineProperty(vscode.env, 'openExternal', { configurable: true, value: async (u) => { opened.push(u.toString(true)); return true; } });

    try {
        const cfg = vscode.workspace.getConfiguration('camra');
        await cfg.update('baseUrl', base + '/v1', vscode.ConfigurationTarget.Global);
        await cfg.update('siteUrl', base, vscode.ConfigurationTarget.Global);
        const { chat } = await vscode.extensions.getExtension('camra.camra').activate();
        await chat.reveal();
        await until('page', () => chat.view);
        assert.equal(chat.signedIn(), false);

        // sign-in
        await vscode.commands.executeCommand('camra.signIn');
        assert.deepEqual(opened, ['https://camra.fr/app/link/?code=WXYZ-4821']);
        assert.equal(chat.signedIn(), true);
        assert.equal(chat.balance, 1234567);
        assert.equal(chat.agent, true);

        const root = vscode.workspace.workspaceFolders[0].uri.fsPath;
        const file = path.join(root, 'calc.js');
        const doc = await vscode.workspace.openTextDocument(file);
        const editor = await vscode.window.showTextDocument(doc);
        const question = () => until('question', () => [...chat.approvals.values()][0]);
        const diffTabs = () => vscode.window.tabGroups.all.flatMap((g) => g.tabs).filter((t) => t.input instanceof vscode.TabInputTextDiff);

        // agent: reads, then edits after a yes; the diff opens and closes; Ctrl+Z works
        script.push(call('read_file', { path: 'calc.js' }), call('edit_file', { path: 'calc.js', old_string: 'a - b', new_string: 'a + b' }), { content: 'Corrigé.' });
        let turn = chat.send('Corrige add');
        let q = await question();
        assert.equal(q.request.kind, 'edit');
        assert.ok(doc.getText().includes('a - b'), 'nothing applied before the answer');
        await until('diff', () => diffTabs().length === 1);
        q.resolve('allow');
        await turn;
        assert.equal(diffTabs().length, 0);
        assert.equal(vscode.window.activeTextEditor?.document, doc, 'back on the file');
        assert.ok(doc.getText().includes('a + b'));
        assert.ok(fs.readFileSync(file, 'utf8').includes('a + b'), 'saved');
        assert.equal(chat.conv.messages.at(-1).content, 'Corrigé.');
        assert.ok(seen[0].messages[0].content.includes(root));
        await vscode.window.showTextDocument(doc);
        await vscode.commands.executeCommand('undo');
        assert.ok(doc.getText().includes('a - b'), 'undo');

        // unsaved work of the user is seen by the agent and never saved for them
        script.push(call('edit_file', { path: 'calc.js', old_string: 'a - b', new_string: 'a * b' }), { content: 'ok' });
        assert.ok(doc.isDirty);
        turn = chat.send('Encore');
        (await question()).resolve('always');
        await turn;
        assert.ok(doc.isDirty && doc.getText().includes('a * b'));
        assert.match(chat.conv.messages.at(-2).content, /not saved/);

        // "always" covers the next edits, but not commands nor files that run by themselves
        script.push(call('write_file', { path: 'new/b.js', content: 'b' }), call('write_file', { path: '.vscode/tasks.json', content: '{}' }), call('run_command', { command: 'echo salut' }), { content: 'ok' });
        turn = chat.send('Encore');
        q = await question();
        assert.ok(fs.existsSync(path.join(root, 'new', 'b.js')));
        assert.equal(q.request.sensitive, true);
        q.resolve('refuse');
        q = await until('command', () => [...chat.approvals.values()].find((x) => x.request.kind === 'command'));
        q.resolve('allow');
        await turn;
        assert.ok(!fs.existsSync(path.join(root, '.vscode', 'tasks.json')));
        assert.match(chat.conv.messages.at(-2).content, /salut\s+\[exit code 0\]/);

        // stop: while the model writes, and while a question is on screen
        script.push({ content: 'début', hang: true });
        turn = chat.send('Longtemps');
        await until('request', () => seen.at(-1).messages.at(-1).content === 'Longtemps');
        await new Promise((r) => setTimeout(r, 300));
        chat.running.abort();
        await turn;
        assert.equal(chat.conv.messages.at(-2).content, 'début');
        assert.ok(chat.conv.messages.at(-1).error);
        script.push(call('run_command', { command: 'echo non' }));
        turn = chat.send('Commande');
        await question();
        chat.running.abort();
        await turn;
        assert.equal(chat.approvals.size, 0);

        // selection joined to the message
        editor.selection = new vscode.Selection(0, 0, 1, 5);
        script.push({ content: 'Une addition.' });
        await vscode.window.showTextDocument(doc, { selection: new vscode.Range(0, 0, 2, 1) });
        await vscode.commands.executeCommand('camra.explain');
        assert.match(seen.at(-1).messages.at(-1).content, /File calc\.js:1-3:\n```javascript\nfunction add/);
        assert.deepEqual(chat.conv.messages.at(-2).files, ['calc.js:1-3']);

        // edit the selection
        const { showInputBox, showInformationMessage } = vscode.window;
        script.push({ content: '```js\n  return a / b;\n```' });
        await vscode.window.showTextDocument(doc, { selection: new vscode.Range(1, 4, 1, 4) });
        vscode.window.showInputBox = async () => 'divise';
        vscode.window.showInformationMessage = async (_, apply) => { assert.equal(diffTabs().length, 1); return apply; };
        try { await vscode.commands.executeCommand('camra.edit'); }
        finally { Object.assign(vscode.window, { showInputBox, showInformationMessage }); }
        assert.equal(doc.getText(), 'function add(a, b) {\n  return a / b;\n}\n\nmodule.exports = { add };\n');

        // conversations are kept, the key is not in them
        const old = chat.conv.id;
        await chat.newChat();
        assert.equal(chat.conv.messages.length, 0);
        const list = await chat.list();
        assert.equal(list[0].id, old);
        assert.ok(!JSON.stringify(list).includes('sk-test'));

        await vscode.commands.executeCommand('camra.signOut');
        assert.equal(chat.signedIn(), false);
        console.log('VS Code tests: OK');
    } finally {
        Object.defineProperty(vscode.env, 'openExternal', { configurable: true, value: openExternal });
        server.closeAllConnections();
        server.close();
    }
};
