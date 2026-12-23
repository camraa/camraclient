'use strict';
// Where the agent works: a copy of the repository, and a Docker container for each command.
// The model reads text that anyone may have written (the repository, an issue, a web page), so a command it runs is not
// trusted. A command never sees the Camra key, the GitHub token or the files of the runner: only the copy of the project.
//   <root>/work   the project, mounted in the container, with a throwaway .git
//   <root>/home   home folder of the commands (caches), kept from one command to the next
//   <root>/git    the real git folder. Never mounted: a hook or a setting written by a command must not run here
const fs = require('node:fs');
const path = require('node:path');
const { spawn } = require('node:child_process');
const { trunc } = require('../vscode/lib/tools');

const MAX_KEPT = 120_000;                       // characters of output kept from a command
const MAX_LIST = 20_000_000;                    // the same for git: a list of files must not be cut
// Never committed, even in a project without a .gitignore
const IGNORED = ['node_modules/', '.venv/', '__pycache__/', '.env', '.DS_Store'];
const IMAGES = [
    [/^package\.json$/, 'node:lts'],
    [/\.(sln|slnx|csproj|fsproj)$/, 'mcr.microsoft.com/dotnet/sdk:10.0'],
    [/^(pyproject\.toml|requirements.*\.txt|setup\.py)$/, 'python:3'],
    [/^Cargo\.toml$/, 'rust:1'],
    [/^go\.mod$/, 'golang:1'],
    [/^pom\.xml$/, 'maven:3'],
    [/^Gemfile$/, 'ruby:3'],
    [/^composer\.json$/, 'composer:2'],
];

/** Docker image for a project, from the names at its root. */
const imageFor = (names) => IMAGES.find(([re]) => names.some((n) => re.test(n)))?.[1] || 'node:lts';

/** Runs a program, without a shell. */
function exec(file, args, { env, signal, onStop, max = MAX_KEPT } = {}) {
    return new Promise((done, fail) => {
        const child = spawn(file, args, { env: env || process.env, stdio: ['ignore', 'pipe', 'pipe'] });
        let out = '';
        const add = (s) => { if (out.length < max) out += s; };
        for (const s of [child.stdout, child.stderr]) { s.setEncoding('utf8'); s.on('data', add); }
        const stop = () => { onStop(); child.kill('SIGKILL'); };
        if (signal?.aborted) stop(); else signal?.addEventListener('abort', stop, { once: true });
        const end = (f, v) => { signal?.removeEventListener('abort', stop); f(v); };
        child.once('error', (err) => end(fail, err));
        child.once('close', (code) => end(done, { code, out }));
    });
}

async function must(what, file, args, options) {
    const { code, out } = await exec(file, args, options);
    if (code !== 0) throw new Error(`${what} failed: ${out.trim().slice(-600)}`);
    return out;
}

class Sandbox {
    /** `remote`: address of the repository. `token`: given to git through its environment, never written on disk. */
    constructor({ root, remote, token }) {
        this.work = path.join(root, 'work');
        this.home = path.join(root, 'home');
        this.gitDir = path.join(root, 'git');
        for (const d of [this.work, this.home]) fs.mkdirSync(d, { recursive: true });
        this.remote = remote;
        this.count = 0;
        this.env = {
            PATH: process.env.PATH, HOME: root, GIT_CONFIG_GLOBAL: '/dev/null', GIT_CONFIG_NOSYSTEM: '1', GIT_TERMINAL_PROMPT: '0',
            GIT_CONFIG_COUNT: '1', GIT_CONFIG_KEY_0: `http.${new URL(remote).origin}/.extraheader`,
            GIT_CONFIG_VALUE_0: `AUTHORIZATION: basic ${Buffer.from(`x-access-token:${token}`).toString('base64')}`,
        };
    }

    async git(...args) {
        const out = await must(`git ${args.find((a) => /^[a-z-]+$/.test(a) && a !== '-c')}`, 'git',
            [`--git-dir=${this.gitDir}`, `--work-tree=${this.work}`, '-c', 'core.hooksPath=/dev/null', ...args], { env: this.env, max: MAX_LIST });
        return out.trim();
    }

    /** Downloads one branch. */
    async open(branch) {
        await must('git init', 'git', ['init', '-q', '--bare', this.gitDir], { env: this.env });
        await this.git('config', 'core.bare', 'false');
        await this.git('remote', 'add', 'origin', this.remote);
        await this.git('fetch', '-q', '--depth=50', 'origin', `+refs/heads/${branch}:refs/remotes/origin/${branch}`);
        await this.git('checkout', '-q', '-B', branch, `refs/remotes/origin/${branch}`);
        this.start = await this.git('rev-parse', 'HEAD');
        fs.appendFileSync(path.join(this.gitDir, 'info', 'exclude'), `\n${IGNORED.join('\n')}\n`);
        fs.cpSync(this.gitDir, path.join(this.work, '.git'), { recursive: true });
    }

    async prepare(image) {
        this.image = image || imageFor(fs.readdirSync(this.work));
        if (!/^[a-z0-9][\w./:@-]*$/i.test(this.image)) throw new Error(`"${this.image}" is not the name of a Docker image.`);
        if ((await exec('docker', ['image', 'inspect', this.image])).code !== 0) await must(`Downloading ${this.image}`, 'docker', ['pull', '-q', this.image]);
        return this.image;
    }

    /** One command in its own container: nothing it starts is still running when it ends. */
    async run(command, seconds, signal) {
        const name = `camra-${process.pid}-${++this.count}`;
        const limit = AbortSignal.timeout(seconds * 1000);
        const onStop = () => spawn('docker', ['rm', '-f', name], { stdio: 'ignore' }).on('error', () => {});
        const { code, out } = await exec('docker', ['run', '--rm', '--init', '--name', name,
            '--user', `${process.getuid()}:${process.getgid()}`, '--cap-drop', 'ALL', '--security-opt', 'no-new-privileges', '--pids-limit', '4096',
            '-v', `${this.work}:/work`, '-v', `${this.home}:/home/camra`, '-w', '/work',
            '-e', 'HOME=/home/camra', '-e', 'CI=true', '-e', 'GOPATH=/home/camra/go', '-e', 'CARGO_HOME=/home/camra/cargo',
            '--entrypoint', '/bin/sh', this.image, '-c', command], { signal: AbortSignal.any([signal, limit]), onStop });
        signal.throwIfAborted();
        return trunc(out || '(no output)\n') + (limit.aborted ? `\n[stopped after ${seconds} s]` : `\n[exit code ${code}]`);
    }

    /** Commits what changed. Returns { files, workflows }: `workflows` = changes left out, GitHub refuses them from an action. */
    async commit(message) {
        dropGit(this.work);
        await this.git('add', '-A');
        const changed = async () => (await this.git('diff', '--cached', '--name-only', '--no-renames', '-z', this.start)).split('\0').filter(Boolean);
        const workflows = (await changed()).filter((f) => f.startsWith('.github/workflows/'));
        if (workflows.length) await this.git('reset', '-q', this.start, '--', '.github/workflows');
        const files = await changed();
        if (files.length) await this.git('-c', 'user.name=Camra', '-c', 'user.email=41898282+github-actions[bot]@users.noreply.github.com', 'commit', '-q', '-m', message);
        return { files, workflows };
    }

    push(branch) { return this.git('push', '-q', 'origin', `HEAD:refs/heads/${branch}`); }
}

/** Removes every .git of the copy, nested ones included: git reads the settings found there, and they can start programs. */
function dropGit(dir) {
    for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
        const file = path.join(dir, e.name);
        if (e.name.toLowerCase() === '.git') fs.rmSync(file, { recursive: true, force: true });
        else if (e.isDirectory()) dropGit(file);
    }
}

module.exports = { Sandbox, imageFor };
