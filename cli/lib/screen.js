'use strict';
// What is written during an answer: text, tools, and a small animation while nothing comes.
const { colors, Markdown } = require('./text');

const FRAMES = '⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏';

class Screen {
    /** @param {{out: object, env: object, label: string}} o out: where to write; label: text of the animation */
    constructor({ out, env, label }) {
        this.stream = out;
        this.label = label;
        this.live = !!out.isTTY && env.TERM !== 'dumb';
        this.color = this.live && !env.NO_COLOR;
        this.c = colors(this.color);
        this.atStart = true;
        this.md = new Markdown((s) => this.write(s), this.color);
    }

    write(s) {
        if (!s) return;
        this.wait(false);
        this.stream.write(s);
        this.atStart = s.endsWith('\n');
    }
    /** A line of its own. */
    line(s = '') { this.write((this.atStart ? '' : '\n') + s + '\n'); }

    text(s) {
        this.md.push(s);
        this.wait(true, 700);    // the model can go quiet in the middle of a line, to prepare a tool call
    }
    endText() {
        this.md.end();
        if (!this.atStart) this.write('\n');
    }

    /** Shows or hides the animation, which leaves the cursor where the text goes on. */
    wait(on, after = 0) {
        clearTimeout(this.delay);
        if (!on) {
            clearInterval(this.timer);
            this.timer = null;
            if (this.drawn) this.stream.write('\x1b[K');
            this.drawn = false;
            return;
        }
        if (!this.live || this.timer) return;
        if (after) { this.delay = setTimeout(() => this.wait(true), after); return; }
        const since = Date.now();
        const draw = () => {
            const s = Math.floor((Date.now() - since) / 1000);
            const frame = FRAMES[Math.floor(Date.now() / 100) % FRAMES.length];
            this.stream.write(`\x1b7${this.atStart ? `${this.c.magenta(frame)} ${this.c.dim(this.label + (s ? ` ${s} s` : ''))}` : ` ${this.c.magenta(frame)}`}\x1b8`);
            this.drawn = true;
        };
        this.timer = setInterval(draw, 100);
        draw();
    }
}

module.exports = { Screen };
