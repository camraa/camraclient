'use strict';
// Opens the side panel and tells it what was asked. The panel does the rest (panel.js).

/**
 * The click on the icon, the shortcut or the menu is what lets the extension read this tab ("activeTab"). The panel must
 * be opened from here for that: Chrome gives nothing when it opens the panel by itself (openPanelOnActionClick).
 */
function ask(tab, type, selection = '') {
    chrome.sidePanel.open({ windowId: tab.windowId });   // first, and not awaited: Chrome only accepts it during the click
    chrome.storage.session.set({ [`job:${tab.windowId}`]: { id: crypto.randomUUID(), type, tabId: tab.id, selection } });
}

chrome.action.onClicked.addListener((tab) => ask(tab, 'open'));
chrome.contextMenus.onClicked.addListener((info, tab) => {
    if (tab?.windowId >= 0) ask(tab, info.menuItemId === 'summarize' ? 'summarize' : 'explain', info.selectionText);
});

chrome.runtime.onInstalled.addListener(() => {
    chrome.storage.local.setAccessLevel({ accessLevel: 'TRUSTED_CONTEXTS' });   // the API key: never readable from a page
    const add = (id, contexts, text) => chrome.contextMenus.create({ id, contexts, title: chrome.i18n.getMessage(text) });
    chrome.contextMenus.removeAll(() => {
        add('summarize', ['page'], 'summarize_page');
        add('explain', ['page'], 'explain_page');
        add('selection', ['selection'], 'explain_selection');
    });
});
