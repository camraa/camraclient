/* macOS and Linux: gives the page the same window.chrome.webview as WebView2 on Windows. Loaded first.
   The system shares the native channel with every frame, artifacts and web preview included: each message carries a secret that
   only this page has (put in it by desktop/Program.cs), and the app ignores the others. */
(() => {
  const token = window.CAMRA_TOKEN;
  delete window.CAMRA_TOKEN;
  const listeners = [];
  window.external.receiveMessage(text => { const e = { data: JSON.parse(text) }; for (const f of listeners) f(e); });
  window.chrome = { webview: {
    postMessage: o => window.external.sendMessage(token + JSON.stringify(o)),
    addEventListener: (type, f) => { if (type === "message") listeners.push(f); },
  } };
})();
