'use strict';
// Stands for the VS Code API that chat.js uses. window.camraSend is written by Page.kt.
(() => {
    const send = window.camraSend;
    delete window.camraSend;
    let state;
    window.acquireVsCodeApi = () => ({ postMessage: (m) => send(JSON.stringify(m)), getState: () => state, setState: (s) => { state = s; } });

    // the page never goes elsewhere: links open in the browser of the system
    const open = (e) => {
        const a = e.target.closest?.('a[href]');
        if (!a) return;
        e.preventDefault();
        if (e.button < 2) send(JSON.stringify({ type: 'open', url: a.href }));
    };
    addEventListener('click', open);
    addEventListener('auxclick', open);
    // a file dropped on the page would replace it
    const drop = (e) => { if (e.target.id !== 'input' || e.dataTransfer.types.includes('Files')) e.preventDefault(); };
    addEventListener('dragover', drop);
    addEventListener('drop', drop);
})();
