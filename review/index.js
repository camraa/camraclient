'use strict';
// GitHub Action: reviews a pull request with a Camra model, on the customer's own key (see README.md).
// Runs on GitHub's machine, for the customer. It never downloads nor runs the code of the pull request: it reads the changes from the GitHub API.
const fs = require('node:fs');
const { Api } = require('../vscode/lib/api');
const { prepare, messages, parse, review } = require('./lib');

const MAX_OUTPUT = 16_000;                  // the API reserves (input + this) x rate before it answers
const TIMEOUT = 10 * 60_000;
const TRUSTED = ['OWNER', 'MEMBER', 'COLLABORATOR'];

const env = process.env;
const input = (name) => (env[`INPUT_${name.toUpperCase()}`] || '').trim();
// one line per message: a line break would let some text start a workflow command of its own
const say = (level, text) => console.log(`::${level}::${String(text).replace(/%/g, '%25').replace(/\r/g, '%0D').replace(/\n/g, '%0A')}`);
const fail = (text) => { say('error', text); process.exitCode = 1; };

async function github(path, body) {
    const res = await fetch(`${env.GITHUB_API_URL || 'https://api.github.com'}/repos/${env.GITHUB_REPOSITORY}${path}`, {
        method: body ? 'POST' : 'GET',
        headers: { Accept: 'application/vnd.github+json', Authorization: `Bearer ${input('github-token')}`, 'X-GitHub-Api-Version': '2022-11-28', 'User-Agent': 'camra-review' },
        body: body && JSON.stringify(body),
        signal: AbortSignal.timeout(30_000),
    });
    if (!res.ok) throw Object.assign(new Error(`GitHub ${res.status}: ${(await res.text()).slice(0, 300)}`), { status: res.status });
    return res.json();
}

async function changedFiles(number) {
    const files = [];
    for (let page = 1; page <= 30; page++) {                      // GitHub lists 3,000 files at most
        const list = await github(`/pulls/${number}/files?per_page=100&page=${page}`);
        files.push(...list);
        if (list.length < 100) break;
    }
    return files;
}

/** The pull request to review, or null when this event is not for Camra. */
async function target(event) {
    if (env.GITHUB_EVENT_NAME === 'pull_request') {
        if (event.pull_request.draft) return null;
        return { pr: event.pull_request, request: '' };
    }
    if (env.GITHUB_EVENT_NAME === 'issue_comment') {
        const m = /^\/camra(?:\s+([\s\S]*))?$/.exec((event.comment.body || '').trim());
        if (!m || event.action !== 'created' || !event.issue.pull_request) return null;
        // anyone can comment on a public repository, and each review costs tokens
        if (!TRUSTED.includes(event.comment.author_association)) { say('notice', 'Only the owner, members and collaborators of the repository can ask for a review.'); return null; }
        const pr = await github(`/pulls/${event.issue.number}`);
        return pr.state === 'open' ? { pr, request: (m[1] || '').slice(0, 2000) } : null;
    }
    // pull_request_target would let any stranger who opens a pull request spend the tokens
    throw new Error(`The event "${env.GITHUB_EVENT_NAME}" is not supported. Use pull_request and issue_comment, as in the example of the documentation.`);
}

async function main() {
    const key = input('api-key');
    if (key) console.log(`::add-mask::${key}`);
    const event = JSON.parse(fs.readFileSync(env.GITHUB_EVENT_PATH, 'utf8'));
    const t = await target(event);
    if (!t) return console.log('Nothing to review.');
    const { pr, request } = t;
    if (!key) {
        // GitHub gives no secret to a pull request from a fork or from Dependabot
        if (env.GITHUB_EVENT_NAME === 'pull_request' && (pr.head.repo?.full_name !== env.GITHUB_REPOSITORY || pr.user?.login === 'dependabot[bot]')) {
            return say('notice', 'No automatic review for this pull request: GitHub does not give it the key. A member of the repository can comment "/camra" to start one.');
        }
        return fail('The Camra key is missing. Add the secret CAMRA_KEY in Settings > Secrets and variables > Actions, and check "api-key" in the workflow.');
    }
    const model = input('model') || 'camra-gpt';
    if (!/^camra-[\w.-]+$/.test(model)) return fail(`Unknown model "${model}". Use camra-gpt, camra-arion or camra-beast.`);
    const max = Number(input('max-diff') || 120_000);
    if (!(max > 0)) return fail('"max-diff" must be a number of characters.');

    const { diff, read, skipped } = prepare(await changedFiles(pr.number), max);
    if (!diff) return say(skipped.length ? 'warning' : 'notice', skipped.length ? `Nothing reviewed: ${skipped.length} file(s) too big or sensitive. "max-diff" can be raised.` : 'No code to review in this pull request.');
    console.log(`Reviewing ${read.size} file(s), ${diff.length} characters, with ${model}.`);

    const api = new Api(() => ({ baseUrl: env.CAMRA_API_URL || 'https://api.camra.fr/v1', key }));
    let content, usage = null;
    try {
        ({ content } = await api.chat({ model, maxTokens: MAX_OUTPUT, messages: messages({ pr, diff, language: input('language'), instructions: input('instructions'), request }) },
            { onUsage: (u) => { usage = u; }, signal: AbortSignal.timeout(TIMEOUT) }));
    } catch (err) {
        if (err.status === 401 || err.status === 403) return fail('Camra refused the key. Check the secret CAMRA_KEY: https://camra.fr/panel/?tab=keys');
        // an empty balance or an outage must not turn the customer's pull request red
        if (err.status === 429) return say('warning', `No review: not enough tokens on the Camra account, or too many requests (${err.message}). https://camra.fr/panel/`);
        return say('warning', `No review: Camra did not answer (${err.message}). Comment "/camra" to try again.`);
    }
    const answer = parse(content);
    if (!answer) return say('warning', 'No review: the answer of the model could not be read. Comment "/camra" to try again.');

    const post = (inline) => github(`/pulls/${pr.number}/reviews`, review({ answer, read, skipped, model, usage, sha: pr.head.sha, inline }));
    let done;
    try { done = await post(true); } catch (err) {
        if (err.status !== 422) throw err;
        done = await post(false);                                 // a line GitHub does not accept: everything goes in the text
    }
    console.log(`Review posted with ${answer.findings.length} finding(s): ${done.html_url}`);
}

main().catch((err) => fail(/GitHub 403/.test(err.message) ? `${err.message}\nThe workflow needs "permissions: pull-requests: write".` : err.message));
