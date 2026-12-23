'use strict';
// Texts are written in English in the code; l10n/<language>.json has the seven others.
const LANGS = ['en', 'fr', 'es', 'de', 'pt', 'it', 'zh', 'ru'];

/** Language asked by CAMRA_LANG, else by the terminal, else by the system. */
function language(env = process.env, system = Intl.DateTimeFormat().resolvedOptions().locale) {
    const wanted = env.CAMRA_LANG || env.LC_ALL || env.LC_MESSAGES || env.LANG || system || 'en';
    const lang = wanted.slice(0, 2).toLowerCase();
    return LANGS.includes(lang) ? lang : 'en';
}

function translator(lang) {
    const texts = lang === 'en' ? {} : require(`../l10n/${lang}.json`);
    return (text, ...values) => (texts[text] || text).replace(/\{(\d)\}/g, (_, i) => values[i]);
}

module.exports = { LANGS, language, translator };
