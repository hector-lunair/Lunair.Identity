// Tests conformance/run.mjs with a stand-in for the conformance suite.
import assert from 'node:assert/strict';
import { afterEach, test } from 'node:test';
import { runPlan } from '../../conformance/run.mjs';

const realFetch = globalThis.fetch;
afterEach(() => { globalThis.fetch = realFetch; });

/** Answers like the suite. Each test in `outcomes` goes through its statuses, then gives its result and log. */
function startSuite(outcomes, { refusals = 0 } = {}) {
    const requests = [];
    const running = new Map();
    globalThis.fetch = async (url, { method, body }) => {
        const { pathname, searchParams } = new URL(url);
        const [, , area, id] = pathname.split('/');
        requests.push({ method, path: pathname, body });
        if (refusals-- > 0) throw new TypeError('fetch failed');

        if (area === 'plan') {
            return Response.json({ id: 'plan', modules: Object.keys(outcomes).map((testModule) => ({ testModule })) });
        }
        if (area === 'runner' && method === 'POST' && !id) {
            const name = searchParams.get('test');
            running.set(name, [...outcomes[name].statuses ?? ['FINISHED']]);
            return Response.json({ id: name });
        }
        if (area === 'info') {
            const statuses = running.get(id);
            return Response.json({ status: statuses.length > 1 ? statuses.shift() : statuses[0], result: outcomes[id].result });
        }
        return Response.json(area === 'log' ? outcomes[id].log ?? [] : {});
    };
    return requests;
}

async function run(only) {
    const lines = [];
    const succeeded = await runPlan({ only, print: (line) => lines.push(line), interval: 1 });
    return { succeeded, lines };
}

test('results that need no fix are accepted', async () => {
    startSuite({ a: { result: 'PASSED' }, b: { result: 'SKIPPED' }, c: { result: 'REVIEW' }, d: { result: 'WARNING' } });

    const { succeeded, lines } = await run();

    assert.equal(succeeded, true);
    assert.match(lines.at(-1), /^4 tests: /);
});

test('a failed test fails the run and shows why, on one line', async () => {
    startSuite({
        good: { result: 'PASSED' },
        bad: { result: 'FAILED', log: [{ result: 'FAILURE', src: 'Check', msg: 'Wrong\nvalue' }, { result: 'SUCCESS', src: 'Other', msg: 'Fine' }] }
    });

    const { succeeded, lines } = await run();

    assert.equal(succeeded, false);
    assert.ok(lines.some((line) => line.trim() === 'FAILURE: Check: Wrong value'));
    assert.ok(lines.some((line) => line.endsWith('/log-detail.html?log=bad')));
    assert.ok(!lines.some((line) => line.includes('Fine')));
});

test('an interrupted test fails the run', async () => {
    startSuite({ a: { statuses: ['RUNNING', 'INTERRUPTED'], result: 'PASSED' } });

    assert.equal((await run()).succeeded, false);
});

test('a test that waits to be started is started once', async () => {
    const requests = startSuite({ a: { statuses: ['CONFIGURED', 'CONFIGURED', 'FINISHED'], result: 'PASSED' } });

    assert.equal((await run()).succeeded, true);
    assert.equal(requests.filter(({ method, path }) => method === 'POST' && path === '/api/runner/a').length, 1);
});

test('an ID that could change the address is refused', async () => {
    const requests = startSuite({ '../plan?x=': { result: 'PASSED' } });

    await assert.rejects(run(), /unexpected test ID/);
    assert.ok(!requests.some(({ path }) => path.startsWith('/api/info') || path.startsWith('/api/log')));
});

test('only the named tests run, and none is a failure', async () => {
    startSuite({ a: { result: 'PASSED' }, b: { result: 'FAILED' } });

    assert.equal((await run(['a'])).succeeded, true);
    assert.equal((await run(['missing'])).succeeded, false);
});

test('each plan has its own alias, so tests can run at the same time', async () => {
    const requests = startSuite({ a: { result: 'PASSED' } });

    await run();

    const aliases = requests.filter(({ path }) => path === '/api/plan').map(({ body }) => JSON.parse(body).alias);
    assert.deepEqual(aliases, ['lunair-1', 'lunair-2', 'lunair-3', 'lunair-4']);
});

test('waits for the suite to start, but not after a real error', async () => {
    startSuite({ a: { result: 'PASSED' } }, { refusals: 2 });
    assert.equal((await run()).succeeded, true);

    let calls = 0;
    globalThis.fetch = async () => { calls++; return new Response('Broken', { status: 500 }); };
    await assert.rejects(run(), /500 Broken/);
    assert.equal(calls, 1);
});
