// Runs the Basic OP conformance tests against the local app. See the README, "OpenID conformance tests".
// Usage: node conformance/run.mjs [test name...]
import { readFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';

const suite = 'http://localhost:8080/api';
const page = 'https://localhost.emobix.co.uk:8443';
const planName = 'oidcc-basic-certification-test-plan';
const variant = { server_metadata: 'discovery', client_registration: 'static_client' };
const lanes = ['lunair-1', 'lunair-2', 'lunair-3', 'lunair-4']; // ConformanceSeeder registers their addresses.
const timeout = 90_000; // The slowest tests wait 30 seconds on purpose.

const accepted = ['PASSED', 'WARNING', 'REVIEW', 'SKIPPED'];

const wait = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
const toLine = (text) => String(text).replace(/[\r\n]+/g, ' ');

async function call(method, path, query = {}, body = undefined) {
    const response = await fetch(`${suite}/${path}?${new URLSearchParams(query)}`,
        // The suite refuses plain HTTP unless it seems to come from its own proxy.
        { method, body, headers: { 'Content-Type': 'application/json', 'X-Forwarded-Proto': 'https' } });
    if (!response.ok) {
        throw new Error(`${method} ${path}: ${response.status} ${await response.text()}`);
    }
    return response.json();
}

async function waitForSuite(interval) {
    for (const end = Date.now() + 90_000; ; await wait(interval)) {
        try {
            return await call('GET', 'runner/available');
        } catch (error) {
            // Only a refused connection means that it is still starting.
            if (!(error instanceof TypeError) || Date.now() > end) throw error;
        }
    }
}

async function runTest(planId, { testModule, variant }, interval) {
    const { id } = await call('POST', 'runner', { test: testModule, plan: planId, variant: JSON.stringify(variant ?? {}) });
    // It becomes part of the next addresses, so it must not be able to change them.
    if (!/^[A-Za-z0-9]+$/.test(id)) {
        throw new Error('The suite returned an unexpected test ID.');
    }

    let info;
    let started = false;
    for (const end = Date.now() + timeout; Date.now() < end; await wait(interval)) {
        info = await call('GET', `info/${id}`);
        if (info.status === 'CONFIGURED' && !started) {
            started = true;
            await call('POST', `runner/${id}`);
        }
        if (['FINISHED', 'INTERRUPTED'].includes(info.status)) break;
    }

    const finished = info.status === 'FINISHED';
    const problems = (await call('GET', `log/${id}`))
        .filter((entry) => ['FAILURE', 'WARNING'].includes(entry.result))
        .map((entry) => `${entry.result}: ${entry.src}: ${entry.msg}`);
    return { name: testModule, result: finished ? info.result : info.status, problems, url: `${page}/log-detail.html?log=${id}` };
}

/** @returns {Promise<boolean>} Whether no test failed. */
export async function runPlan({ only = [], print = console.log, interval = 500 } = {}) {
    await waitForSuite(interval);
    const config = JSON.parse(await readFile(new URL('basic-op.json', import.meta.url), 'utf8'));
    const plans = await Promise.all(lanes.map((alias) => call('POST', 'plan',
        { planName, variant: JSON.stringify(variant) }, JSON.stringify({ ...config, alias }))));

    // Tests that share an alias would receive each other's responses, so each lane runs one at a time.
    const queue = plans[0].modules.filter(({ testModule }) => only.length === 0 || only.includes(testModule));
    const results = [];
    await Promise.all(plans.map(async (plan) => {
        for (let test = queue.shift(); test; test = queue.shift()) {
            const result = await runTest(plan.id, test, interval);
            results.push(result);
            print(toLine(`${result.result.padEnd(11)} ${result.name}`));
            if (!['PASSED', 'SKIPPED'].includes(result.result)) {
                [...result.problems, result.url].forEach((line) => print(toLine(`            ${line}`)));
            }
        }
    }));

    const totals = Object.entries(Object.groupBy(results, ({ result }) => result)).map(([name, list]) => `${list.length} ${name}`);
    print(toLine(`${results.length} tests: ${totals.join(', ')}`));
    return results.length > 0 && results.every(({ result }) => accepted.includes(result));
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
    process.exitCode = await runPlan({ only: process.argv.slice(2) }) ? 0 : 1;
}
