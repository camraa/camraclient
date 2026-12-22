'use strict';
// Shows a proposed change as a VS Code diff, and applies it as an edit the user can undo with Ctrl+Z.
const vscode = require('vscode');

const SCHEME = 'camra-diff';

class Diffs {
    constructor(context) {
        this.texts = new Map();
        this.n = 0;
        context.subscriptions.push(vscode.workspace.registerTextDocumentContentProvider(SCHEME, { provideTextDocumentContent: (uri) => this.texts.get(uri.query) ?? '' }));
    }

    /** Opens the diff in its own tab (a preview would replace the file being looked at), without taking the focus. Returns a function that closes it. */
    async show(uri, before, after) {
        const id = String(++this.n);
        // same path as the file, for its icon and its colours
        const side = (name, text) => { this.texts.set(id + name, text); return vscode.Uri.from({ scheme: SCHEME, path: uri.path, query: id + name }); };
        const left = side('a', before ?? ''), right = side('b', after);
        const name = uri.path.split('/').pop();
        await vscode.commands.executeCommand('vscode.diff', left, right, vscode.l10n.t('{0} (CAMRA proposal)', name), { preserveFocus: true, preview: false });
        return async () => {
            const tabs = vscode.window.tabGroups.all.flatMap((g) => g.tabs).filter((tab) => tab.input instanceof vscode.TabInputTextDiff && tab.input.modified.toString() === right.toString());
            if (tabs.length) await vscode.window.tabGroups.close(tabs, true);
            this.texts.delete(id + 'a');
            this.texts.delete(id + 'b');
        };
    }
}

/** Replaces only the part that differs, so that the cursor, folds and breakpoints elsewhere stay in place. */
async function replaceIn(uri, before, after) {
    const document = await vscode.workspace.openTextDocument(uri);
    let a = 0;
    const max = Math.min(before.length, after.length);
    while (a < max && before[a] === after[a]) a++;
    if (a && before[a - 1] === '\r') a--;   // never cut a \r\n in two
    let z = 0;
    while (z < max - a && before[before.length - 1 - z] === after[after.length - 1 - z]) z++;
    if (z && before[before.length - z] === '\n') z--;
    const change = new vscode.WorkspaceEdit();
    change.replace(uri, new vscode.Range(document.positionAt(a), document.positionAt(before.length - z)), after.slice(a, after.length - z));
    if (!(await vscode.workspace.applyEdit(change))) throw new Error('VS Code refused the change.');
    return document;
}

module.exports = { Diffs, replaceIn };
