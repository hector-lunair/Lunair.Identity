// Tests wwwroot/js/auth.js with a minimal stand-in for the page. Run: node --test tests/Lunair.Identity.Tests/auth.test.mjs
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { test } from 'node:test';

const require = createRequire(import.meta.url);
const script = require.resolve('../../src/Lunair.Identity/wwwroot/js/auth.js');

/** Loads the script into a page with only the given elements, and returns the page's moon and pending frames. */
function load({ phase, previousPhase, reducedMotion = false, storageBlocked = false, toggle, input } = {}) {
    const stored = new Map(previousPhase === undefined ? [] : [['moon-phase', String(previousPhase)]]);
    const drawn = [];
    const frames = [];
    const moon = phase === undefined ? null : {
        dataset: { phase: String(phase) },
        setAttribute: (name, value) => drawn.push([name, value])
    };
    const globals = {
        document: {
            getElementById: (id) => ({ 'moon-phase': moon, password: input })[id] ?? null,
            querySelector: () => toggle ?? null
        },
        sessionStorage: {
            getItem: (key) => {
                if (storageBlocked) throw new Error('Storage is blocked');
                return stored.get(key) ?? null;
            },
            setItem: (key, value) => stored.set(key, String(value))
        },
        matchMedia: () => ({ matches: reducedMotion }),
        requestAnimationFrame: (callback) => frames.push(callback)
    };
    for (const [name, value] of Object.entries(globals)) {
        Object.defineProperty(globalThis, name, { value, configurable: true, writable: true });
    }

    delete require.cache[script];
    require(script);
    return { drawn, frames, stored };
}

test('moon moves from the previous phase to the new one, then stops', () => {
    const { drawn, frames, stored } = load({ phase: 1, previousPhase: 0 });
    for (let time = 1000; frames.length > 0; time += 300) {
        assert.ok(time < 5000, 'the animation never ends');
        frames.shift()(time);
    }

    // The arc's radius is the full 312 at both a new moon (sweep 0) and a full moon (sweep 1).
    assert.match(drawn.at(0)[1], /A312\.0 312 0 0 0 320 8 Z$/);
    assert.match(drawn.at(-1)[1], /A312\.0 312 0 0 1 320 8 Z$/);
    assert.ok(drawn.length > 3);
    assert.equal(stored.get('moon-phase'), '1');
});

for (const [reason, page] of Object.entries({
    'on the first page': { phase: 0.5 },
    'when the phase is unchanged': { phase: 0.5, previousPhase: 0.5 },
    'when the user prefers reduced motion': { phase: 0.5, previousPhase: 0, reducedMotion: true },
    'when storage is blocked': { phase: 0.5, previousPhase: 0, storageBlocked: true }
})) {
    test(`moon stays still ${reason}`, () => {
        const { drawn, frames } = load(page);
        assert.equal(drawn.length + frames.length, 0);
    });
}

test('password can be shown and hidden again', () => {
    let click;
    const input = { type: 'password' };
    const toggle = {
        dataset: { togglePassword: 'password' },
        hidden: true,
        textContent: 'Show',
        addEventListener: (_, listener) => { click = listener; },
        setAttribute(name, value) { this[name] = value; }
    };
    load({ toggle, input });
    assert.equal(toggle.hidden, false);

    click();
    assert.deepEqual([input.type, toggle.textContent, toggle['aria-label']], ['text', 'Hide', 'Hide password']);
    click();
    assert.deepEqual([input.type, toggle.textContent, toggle['aria-label']], ['password', 'Show', 'Show password']);
});
