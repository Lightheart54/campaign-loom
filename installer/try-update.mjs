// Updates the installed app from inside it, in a browser: node try-update.mjs webkit PICTURES 99.0.0. The app has to be started with
// --Updates=FOLDER, where the folder has that version. The release workflows run it after try.mjs. It changes the installed app, so don't run it on your own PC.
import * as playwright from 'playwright';

const [kind, pictures, version, address = 'http://localhost:5210'] = process.argv.slice(2);
const browser = await playwright[kind].launch();
const page = await browser.newPage({ viewport: { width: 1280, height: 860 } });
const errors = [];
page.on('pageerror', e => errors.push(e.message));
const shot = name => page.screenshot({ path: `${pictures}/${name}.png` });
try {
    // The first page finds it without being asked.
    await page.goto(address, { waitUntil: 'networkidle' });
    await page.getByRole('link', { name: "See what's new" }).click();
    await page.getByRole('heading', { name: `Version ${version} is out` }).waitFor();
    await shot('update-offered');
    await page.getByRole('button', { name: /^Download it/ }).click();
    const restart = page.getByRole('button', { name: 'Restart and update' });
    await restart.waitFor({ timeout: 120000 });
    await shot('update-ready');
    const from = Date.now();
    await restart.click();
    await page.getByRole('heading', { name: 'Updating Campaign Loom' }).waitFor();
    await shot('updating');
    // The same tab has to come back by itself, in the new version.
    await page.getByText(`Campaign Loom was updated to version ${version}.`).waitFor({ timeout: 360000 });
    console.log(`Updated to ${version} in ${Math.round((Date.now() - from) / 1000)} seconds.`);
    await page.waitForLoadState('networkidle');
    await shot('updated');
    await page.goto(`${address}/updates`, { waitUntil: 'networkidle' });
    await page.getByText(`You have Campaign Loom ${version}.`).waitFor();
    if (errors.length) throw new Error(`Errors on the pages:\n${errors.join('\n')}`);
} catch (e) {
    await shot('update-failed');
    console.error(await page.locator('body').innerText().catch(() => ''));
    throw e;
} finally { await browser.close(); }
