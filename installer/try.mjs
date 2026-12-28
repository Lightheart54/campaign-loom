// Uses the installed app in a browser: node try.mjs webkit PICTURES. The workflow "Release" runs it on a clean Mac, where WebKit stands
// for Safari, and on a clean Windows PC, where Chromium stands for Edge and Chrome. It makes a campaign, so don't run it on your own PC.
import * as playwright from 'playwright';

const [kind, pictures, address = 'http://localhost:5210'] = process.argv.slice(2);
const browser = await playwright[kind].launch();
const page = await browser.newPage({ viewport: { width: 1280, height: 860 } });
const errors = [];
page.on('pageerror', e => errors.push(e.message));
const shot = name => page.screenshot({ path: `${pictures}/${name}.png` });
try {
    await page.goto(address, { waitUntil: 'networkidle' });
    await shot('first-page');
    // This needs Git, to download the example and to save its first snapshot.
    await page.getByRole('link', { name: 'Try the example' }).click();
    await page.getByRole('button', { name: 'Create campaign' }).click();
    await page.waitForURL(u => !['/', '/new'].includes(u.pathname), { timeout: 90000 });
    await page.waitForLoadState('networkidle');
    await shot('campaign');

    await page.goto(`${address}/claude`, { waitUntil: 'networkidle' });
    await page.getByRole('button', { name: 'Use Claude', exact: true }).click();
    await page.getByRole('button', { name: 'Install Claude Code' }).waitFor({ timeout: 60000 });
    await shot('claude');

    await page.goto(address, { waitUntil: 'networkidle' });
    await page.getByRole('button', { name: 'Quit Campaign Loom' }).click();
    await page.getByRole('heading', { name: 'Campaign Loom has stopped' }).waitFor();
    if (errors.length) throw new Error(`Errors on the pages:\n${errors.join('\n')}`);
} catch (e) {
    await shot('failed');
    console.error(await page.locator('body').innerText().catch(() => ''));
    throw e;
} finally { await browser.close(); }
