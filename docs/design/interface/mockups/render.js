// Renders each mockup board to a PNG beside this file: node render.js
const { chromium } = require('playwright');
const path = require('path');
(async () => {
  const browser = await chromium.launch();
  const page = await browser.newPage({ viewport: { width: 1360, height: 900 }, deviceScaleFactor: 2 });
  page.on('pageerror', error => { console.error(error); process.exitCode = 1; });
  await page.goto('file://' + path.join(__dirname, 'mockups.html'));
  // Segoe UI is not installed off Windows. Selawik is Microsoft's open font with the same metrics.
  await page.addStyleTag({ content: 'body, .ch text { font-family: Selawik, "Segoe UI", sans-serif !important }' });
  await page.evaluate(() => document.fonts.ready);
  for (const board of await page.$$('.board')) {
    const id = await board.getAttribute('id');
    const clipped = await board.evaluate(e => [...e.querySelectorAll('*')]
      .filter(n => n.scrollWidth > n.clientWidth + 2 && n.clientWidth && getComputedStyle(n).display !== 'inline').map(n => n.className + ':' + n.textContent.slice(0, 40)));
    await board.screenshot({ path: path.join(__dirname, id + '.png') });
    console.log(id, clipped.length ? clipped : 'ok');
  }
  await browser.close();
})();
