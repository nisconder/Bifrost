// Run against an isolated integration or an unpacked release. Only the supplied files can load.
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');
const { chromium } = require(path.join(process.env.USERPROFILE, '.cache/codex-runtimes/codex-primary-runtime/dependencies/node/node_modules/playwright'));

async function snapshot(root) {
  const files = new Map();
  async function collect(prefix) {
    for (const entry of await fs.readdir(path.join(root,prefix),{withFileTypes:true})) {
      const name = prefix ? prefix+'/'+entry.name : entry.name;
      if (entry.isDirectory()) await collect(name);
      else if (entry.isFile()) files.set(name,await fs.readFile(path.join(root,name)));
      else throw new Error('Unexpected release entry '+name);
    }
  }
  await collect('');
  const hash = crypto.createHash('sha256');
  for (const name of [...files.keys()].sort((a,b)=>Buffer.compare(Buffer.from(a),Buffer.from(b)))) {
    hash.update(name+'\0');
    hash.update(crypto.createHash('sha256').update(files.get(name)).digest());
  }
  return {files,sha256:hash.digest('hex')};
}

async function check(publicDir) {
  const source = await snapshot(publicDir);
  const origin = 'http://127.0.0.1:41891';
  const mime = { '.html':'text/html', '.js':'text/javascript', '.css':'text/css', '.png':'image/png', '.svg':'image/svg+xml' };
  const errors = [];
  const served = {};
  const browser = await chromium.launch({ channel:'chrome', headless:true, args:['--disable-background-networking'] });
  try {
    const context = await browser.newContext({ viewport:{width:1280,height:800}, serviceWorkers:'block' });
    await context.route('**/*', async route => {
      const url = new URL(route.request().url());
      if (url.origin !== origin) return route.abort();
      const rel = url.pathname === '/' ? 'index.html' : decodeURIComponent(url.pathname).slice(1);
      const body = source.files.get(rel);
      if (!body) return route.fulfill({ status:404,body:'' });
      if (rel === 'desktop/desktop.js' || rel === 'desktop/desktop.css')
        served[rel] = crypto.createHash('sha256').update(body).digest('hex');
      await route.fulfill({ body, contentType:mime[path.extname(rel)] || 'application/octet-stream' });
    });
    const page = await context.newPage();
    page.setDefaultTimeout(6000);
    page.on('pageerror', e => errors.push(e.message));
    await page.goto(origin);
    const files = page.locator('[role="dialog"][data-win-id="files"]');
    await files.waitFor();
    const title = await files.locator('.fcd-win-titlebar').boundingBox();
    const before = await files.boundingBox();
    await page.mouse.move(title.x+45,title.y+12);
    await page.mouse.down();
    await page.mouse.move(title.x+117,title.y+54,{steps:8});
    await page.mouse.up();
    const after = await files.boundingBox();
    const dragged = after.x > before.x+40 && after.y > before.y+20;
    await page.locator('.fcd-start-btn').click();
    await page.locator('[role="menuitem"][data-app-id="terminal"]').click();
    await page.getByRole('textbox',{name:'终端命令'}).focus();
    const active = () => page.locator('.fcd-win.is-active').getAttribute('data-win-id');
    const activeBefore = await active();
    await page.keyboard.press('F6');
    const activeAfter = await active();
    const narrow = {width:390,height:844};
    await page.setViewportSize(narrow);
    // ResizeObserver and the app's layout commit may run after setViewportSize resolves.
    // Wait for rendering, independently of whether the focus checks below will pass.
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    // A background window must not receive focus, even if a mounted app restores its input focus.
    const focus = await page.evaluate(() => {
      const current = document.querySelector('.fcd-win.is-active');
      const background = [...document.querySelectorAll('.fcd-win')].find(w=>w!==current);
      const control = background.querySelector('button:not([disabled]),input:not([disabled])');
      control.focus();
      return { active:current.getAttribute('data-win-id'), focusInBackground:background.contains(document.activeElement),
        backgroundDisplay:getComputedStyle(background).display, backgroundInert:background.inert,
        horizontalOverflow:document.documentElement.scrollWidth>innerWidth };
    });
    const checks = { initialFileManager:!!before, drag:dragged,
      keyboardWindowSwitch:activeBefore==='terminal' && activeAfter!==activeBefore,
      narrowFocusContained:!focus.focusInBackground, narrowNoOverflow:!focus.horizontalOverflow, noPageErrors:errors.length===0 };
    return { served, publicTreeSha256:source.sha256, checks, observations:{activeBefore,activeAfter,narrow:focus,pageErrors:errors},
      passed:Object.values(checks).every(Boolean) };
  } finally { await browser.close(); }
}

check(path.resolve(process.argv[2])).then(async result => {
  if (process.argv[3]) await fs.writeFile(process.argv[3],JSON.stringify(result,null,2)+'\n');
  console.log(JSON.stringify(result));
  process.exitCode = result.passed ? 0 : 1;
}).catch(error=>{ console.error(error.message);process.exitCode=2; });
