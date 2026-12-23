'use strict';
// The keyboard: a line to write, one key for a question, and Ctrl+C or Esc to stop an answer.
const readline = require('node:readline');
const { Writable } = require('node:stream');

const PASTE_MS = 30;

class Input {
    constructor(stdin, stdout) {
        this.stdin = stdin;
        this.stdout = stdout;
        this.history = [];
    }

    /**
     * Text written by the user, or null to leave (Ctrl+D, or Ctrl+C twice). Pasted lines are one message;
     * a line that ends with \ goes on. `secret` hides what is typed.
     */
    line(prompt, { completer, leave = '', secret = false } = {}) {
        return new Promise((done) => {
            const rl = readline.createInterface({
                input: this.stdin, output: secret ? new Writable({ write: (_, __, next) => next() }) : this.stdout, terminal: true, prompt, completer, historySize: secret ? 0 : 200, history: secret ? [] : [...this.history],
            });
            const lines = [];
            let burst = 0, timer, leaving = 0, over = false;
            const end = (value) => {
                if (over) return;
                over = true;
                clearTimeout(timer);
                rl.close();
                if (secret) this.stdout.write('\n');
                else if (value?.trim() && !value.includes('\n')) this.history = [value, ...this.history.filter((h) => h !== value)].slice(0, 200);
                done(value);
            };
            rl.on('line', (text) => {
                lines.push(text);
                burst++;
                clearTimeout(timer);
                timer = setTimeout(() => {
                    if (rl.line) { burst = 0; return; }    // end of a paste, without a line end: the user will press Enter
                    if (burst === 1 && text.endsWith('\\')) {
                        lines[lines.length - 1] = text.slice(0, -1);
                        burst = 0;
                        rl.setPrompt('… ');
                        return rl.prompt();
                    }
                    end(lines.join('\n'));
                }, PASTE_MS);
            });
            rl.on('SIGINT', () => {
                if (secret) return end(null);
                if (rl.line || lines.length) { this.stdout.write('^C\n'); return end(''); }
                if (Date.now() - leaving < 3000) { this.stdout.write('\n'); return end(null); }
                leaving = Date.now();
                this.stdout.write(`\n${leave}\n`);
                rl.prompt();
            });
            rl.on('close', () => { if (!over) this.stdout.write('\n'); end(null); });
            if (secret) this.stdout.write(prompt);
            rl.prompt();
        });
    }

    /** Listens to the keyboard while something runs. Returns a function that stops listening. */
    watch(onStop) {
        const read = (data) => {
            const key = data.toString();
            if (key === '\x03') return onStop();
            if (this.waiting) return key.length === 1 && this.waiting(key);   // a paste never answers a question
            if (key === '\x1b') onStop();
        };
        this.stdin.setRawMode?.(true);
        this.stdin.on('data', read);
        this.stdin.resume();
        return () => {
            this.stdin.off('data', read);
            this.stdin.setRawMode?.(false);
            this.stdin.pause();
        };
    }

    /** One of the keys of `answers` ({ key: value }), while watch() is on. */
    choose(answers, signal) {
        return new Promise((done, fail) => {
            const stop = () => { this.waiting = null; fail(signal.reason); };
            if (signal.aborted) return stop();
            signal.addEventListener('abort', stop, { once: true });
            this.waiting = (key) => {
                const value = answers[key.toLowerCase()];
                if (value === undefined) return;
                this.waiting = null;
                signal.removeEventListener('abort', stop);
                done(value);
            };
        });
    }
}

module.exports = { Input };
