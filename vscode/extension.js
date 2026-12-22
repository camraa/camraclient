'use strict';
const vscode = require('vscode');
const os = require('node:os');
const { Api, ApiError, link, trimUrl } = require('./lib/api');
const { onlyCode } = require('./lib/agent');
const { Chat } = require('./lib/chat');
const { Diffs, replaceIn } = require('./lib/diffs');

const t = vscode.l10n.t;
const SECRET = 'camra.apiKey';
const config = () => vscode.workspace.getConfiguration('camra');

async function activate(context) {
    const version = context.extension.packageJSON.version;
    let key = (await context.secrets.get(SECRET)) || '';
    const api = new Api(() => ({ baseUrl: config().get('baseUrl'), key }));
    const diffs = new Diffs(context);
    const chat = new Chat(context, { api, diffs, signedIn: () => !!key, signIn, enterKey, openAccount });

    const setContext = () => vscode.commands.executeCommand('setContext', 'camra.signedIn', !!key);
    setContext();
    // also raised by the other VS Code windows, which share the key
    context.subscriptions.push(context.secrets.onDidChange(async (e) => {
        if (e.key !== SECRET) return;
        key = (await context.secrets.get(SECRET)) || '';
        setContext();
        chat.account();
    }));
    const saveKey = async (k) => {
        key = k;
        await (k ? context.secrets.store(SECRET, k) : context.secrets.delete(SECRET));
        setContext();
        await chat.account();
    };

    // ---------------------------------------------------------------- account
    function openAccount(page) {
        return vscode.env.openExternal(vscode.Uri.parse(`${trimUrl(config().get('siteUrl'))}/panel/?tab=${page}`));
    }

    let signing;
    async function signIn() {
        if (signing) return;
        signing = new AbortController();
        const stop = signing;
        try {
            const r = await vscode.window.withProgress({ location: vscode.ProgressLocation.Notification, title: 'CAMRA', cancellable: true }, async (progress, token) => {
                token.onCancellationRequested(() => stop.abort());
                return link(config().get('siteUrl'), {
                    version, signal: stop.signal, device: `VS Code · ${os.hostname()}`.slice(0, 64),
                    onCode: async ({ userCode, url }) => {
                        if (!/^https?:\/\//i.test(url)) throw new Error('Bad address');
                        progress.report({ message: t('Confirm in your browser. The page must show the code {0}.', userCode) });
                        await vscode.env.openExternal(vscode.Uri.parse(url));
                    },
                });
            });
            if (r.status === 'approved' && r.api_key) {
                await saveKey(r.api_key);
                vscode.window.showInformationMessage(r.user?.name ? t('Signed in to CAMRA as {0}.', r.user.name) : t('Signed in to CAMRA.'));
            } else vscode.window.showWarningMessage(r.status === 'denied' ? t('Sign-in was refused on camra.fr.') : t('The sign-in code has expired. Try again.'));
        } catch (err) {
            if (!stop.signal.aborted) vscode.window.showErrorMessage(t('Could not sign in to camra.fr: {0}', err.message));
        } finally { signing = undefined; }
    }

    async function enterKey() {
        const k = (await vscode.window.showInputBox({
            title: t('CAMRA API key'), prompt: t('You can find it on camra.fr, in your account, under API keys.'), password: true, ignoreFocusOut: true,
        }))?.trim();
        if (!k) return;
        const test = new Api(() => ({ baseUrl: config().get('baseUrl'), key: k }));
        try { await test.models(); }
        catch (err) {
            if (err instanceof ApiError && (err.status === 401 || err.status === 403)) return void vscode.window.showErrorMessage(t('This API key is not valid.'));
            // the API does not answer: keep the key, the chat shows the error if it lasts
        }
        await saveKey(k);
    }

    // ---------------------------------------------------------------- code actions
    /** The selection, or the whole file. */
    function target() {
        const editor = vscode.window.activeTextEditor;
        if (!editor) { vscode.window.showInformationMessage(t('Open a file first.')); return null; }
        const { document, selection } = editor;
        return { editor, document, range: selection.isEmpty ? null : new vscode.Range(selection.start, selection.end) };
    }
    const problems = (document, range) => vscode.languages.getDiagnostics(document.uri)
        .filter((d) => !range || d.range.intersection(range))
        .slice(0, 20).map((d) => `- ${t('line {0}', d.range.start.line + 1)}: ${d.message}`).join('\n');

    const ask = (prompt) => async () => {
        const x = target();
        if (x) await chat.ask(prompt(x), chat.attachment(x.document, x.range));
    };

    async function edit() {
        const x = target();
        if (!x) return;
        if (!key) return chat.reveal();
        const { document } = x;
        const s = x.editor.selection;
        // no selection: the current line. Whole lines, so that the model sees the indentation.
        const range = new vscode.Range(s.start.line, 0, s.end.line, document.lineAt(s.end.line).text.length);
        const wish = await vscode.window.showInputBox({
            title: t('CAMRA: edit lines {0} to {1}', range.start.line + 1, range.end.line + 1), prompt: t('What should change?'), placeHolder: t('Example: handle errors, add types, make it faster…'),
        });
        if (!wish?.trim()) return;
        const before = document.getText(), at = document.version;
        const around = (a, b) => document.getText(new vscode.Range(Math.max(0, a), 0, Math.min(document.lineCount, b), 0));
        const system = 'You edit code inside an editor. You get a piece of a file, what comes before and after it, and an instruction. '
            + 'Answer with ONLY the code that replaces the piece: no explanation, no Markdown fence, same indentation and style. Never repeat the code before or after.';
        const user = `File: ${vscode.workspace.asRelativePath(document.uri)} (${document.languageId})\n\n<before>\n${around(range.start.line - 80, range.start.line)}</before>\n\n`
            + `<piece>\n${document.getText(range)}\n</piece>\n\n<after>\n${around(range.end.line + 1, range.end.line + 81)}</after>\n\nInstruction: ${wish}`;
        try {
            const answer = await vscode.window.withProgress({ location: vscode.ProgressLocation.Notification, title: t('CAMRA is writing the change…'), cancellable: true }, (_, token) => {
                const stop = new AbortController();
                token.onCancellationRequested(() => stop.abort());
                return api.chat({ model: chat.model, messages: [{ role: 'system', content: system }, { role: 'user', content: user }], effort: config().get('effort') }, { signal: stop.signal })
                    .catch((err) => { if (stop.signal.aborted) return null; throw err; });
            });
            if (!answer) return;
            const eol = document.eol === vscode.EndOfLine.CRLF ? '\r\n' : '\n';
            const code = onlyCode(answer.content).replace(/\r?\n/g, eol);
            if (!answer.content.trim()) return void vscode.window.showWarningMessage(t('The model returned nothing.'));
            const after = before.slice(0, document.offsetAt(range.start)) + code + before.slice(document.offsetAt(range.end));
            if (document.version !== at) return void vscode.window.showWarningMessage(t('The file changed in the meantime: nothing was applied.'));
            if (after === before) return void vscode.window.showInformationMessage(t('The model suggests no change.'));
            const close = await diffs.show(document.uri, before, after);
            const apply = t('Apply');
            const choice = await vscode.window.showInformationMessage(t('Apply this change to {0}?', vscode.workspace.asRelativePath(document.uri)), apply, t('Discard'));
            await close();
            if (choice !== apply) return;
            if (document.getText() !== before) return void vscode.window.showWarningMessage(t('The file changed in the meantime: nothing was applied.'));
            await replaceIn(document.uri, before, after);
            await vscode.window.showTextDocument(document);
            chat.account();
        } catch (err) { chat.showError(err); }
    }

    const commands = {
        'camra.newChat': () => chat.newChat(),
        'camra.history': () => chat.history(),
        'camra.addSelection': () => { const x = target(); if (x) chat.attach(chat.attachment(x.document, x.range)); },
        'camra.edit': edit,
        'camra.explain': ask(() => t('Explain this code.')),
        'camra.fix': ask(({ document, range }) => {
            const list = problems(document, range);
            return list ? t('Fix these problems:') + '\n' + list : t('Find and fix the bugs in this code.');
        }),
        'camra.tests': ask(() => t('Write tests for this code, with the test tools already used in the project.')),
        'camra.signIn': signIn,
        'camra.enterKey': enterKey,
        'camra.signOut': () => saveKey(''),
    };
    for (const [id, run] of Object.entries(commands)) context.subscriptions.push(vscode.commands.registerCommand(id, run));

    context.subscriptions.push(
        vscode.window.registerWebviewViewProvider('camra.chat', chat, { webviewOptions: { retainContextWhenHidden: true } }),
        // light bulb: "Fix with CAMRA" on an error, "Edit with CAMRA" on a selection
        vscode.languages.registerCodeActionsProvider({ scheme: '*' }, {
            provideCodeActions(_, range, ctx) {
                const action = (title, kind, command) => { const a = new vscode.CodeAction(title, kind); a.command = { command, title }; return a; };
                const out = [];
                if (ctx.diagnostics.length) {
                    const a = action(t('Fix with CAMRA'), vscode.CodeActionKind.QuickFix, 'camra.fix');
                    a.diagnostics = [...ctx.diagnostics];
                    out.push(a);
                }
                if (!range.isEmpty) out.push(action(t('Edit with CAMRA'), vscode.CodeActionKind.RefactorRewrite, 'camra.edit'));
                return out;
            },
        }, { providedCodeActionKinds: [vscode.CodeActionKind.QuickFix, vscode.CodeActionKind.RefactorRewrite] }),
    );
    return { chat };   // used by the tests
}

module.exports = { activate, deactivate() {} };
