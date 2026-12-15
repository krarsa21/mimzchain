const { JSDOM } = require('jsdom');
const extract = require('./extract');
const file = process.argv[2];
const html = extract(file);

const EVIL = [
  "x');window.__pwned=1//",                         // breaks out of an inline JS string
  '"><img src=x onerror="window.__pwned=2">',        // breaks out of an attribute
  '<img src=x onerror=window.__pwned=3>',            // plain HTML injection
  "</script><script>window.__pwned=4</script>"
];
const E = EVIL[0], H = EVIL[2];
const ADDR = 'MIMZ' + 'a'.repeat(36);

const home = { mimzPriceUsd:1, marketCapUsd:2, mimzSupply:3, totalTxs:4, totalBlocks:5, latestBlockIndex:6, allLinksValid:true,
  totalHeals:0, brokenSlotsCount:0, activitySeries:[1,2,3],
  latestBlocks:[{ index:6, ageText:H, minerOrLabel:H, dataRoot:H+'0123456789abcdef', rewardText:H }],
  latestTxs:[{ txId:E, ageText:H, from:ADDR, fromLabel:H, to:ADDR, toLabel:H, amount:1, asset:H }] };
const txRow = { txId:E, blockIndex:1, action:H, ageText:H, from:E, fromLabel:H, direction:'IN', to:ADDR, toLabel:H, amount:1, asset:H, fee:H };
const addr = { kind:'address', label:H, address:E, mimzBalance:1, mimzValueUsd:1, totalTokenUsd:1, tokenCount:1, txCount:1,
  latestSentAge:H, firstSentAge:H, fundedBy:E, fundedByAge:H,
  holdings:[{ symbol:'AB', name:H, balance:1, usdPrice:1, usdValue:1, contract:'MCT'+'b'.repeat(36), logo:'' }],
  txs:[txRow, {...txRow, txId:'0123456789abcdef', from:ADDR}] };
const tx = { kind:'tx', tx:{ txId:E, blockIndex:1, ageText:H, from:E, to:E, amount:1, asset:H, action:H, note:H+EVIL[3], signature:H } };
const blk = { kind:'block', block:{ index:1, ageText:H, dataRoot:H, prevDataRoot:H, linkValid:true, miner:H, nonce:H,
  slots:[{ slotId:1, isValid:true, summary:H+EVIL[3], healCount:0, bftVotesCount:8, sigVerified:true, hash:H.repeat(2), chainProof:H.repeat(2) }] } };
const tok = { kind:'token', token:{ name:H, symbol:'AB', contract:'MCT'+'b'.repeat(36), issuer:E, totalSupply:1, usdPrice:1, holders:1, transferCount:1,
  createdAt:1, logo:'', transfers:[{ txId:E, action:H, ageText:H, from:E, to:E, amount:1 }], holderList:[{ address:E, label:H, balance:1, percent:100 }], rules:{} } };

let failures = 0;
const ok = (c, m) => { if (!c) { failures++; console.log('  FAIL:', m); } else console.log('  ok  :', m); };

async function boot(searchResult) {
  const calls = [];
  const dom = new JSDOM(html, {
    url: 'http://localhost/', runScripts: 'dangerously', pretendToBeVisual: true,
    beforeParse(w) {
      w.fetch = async (u) => { calls.push(String(u));
        const body = String(u).includes('/api/explorer/home') ? home : (searchResult || { kind:'none' });
        return { ok:true, json: async () => body }; };
      Object.defineProperty(w.navigator, 'clipboard', { value:{ writeText: (t) => { w.__copied = t; } } });
      w.URL.createObjectURL = () => 'blob:x'; w.HTMLAnchorElement.prototype.click = function(){ w.__downloaded = this.download; };
      w.Blob = class { constructor(parts){ this.parts = parts; w.__csv = parts.join(''); } };
    }
  });
  await new Promise(r => setTimeout(r, 60));
  return { dom, w: dom.window, d: dom.window.document, calls };
}
function audit(name, w, d) {
  ok(w.__pwned === undefined, `${name}: no injected script ran`);
  const withOn = [...d.querySelectorAll('*')].filter(el => [...el.attributes].some(a => a.name.startsWith('on')));
  ok(withOn.length === 0, `${name}: no element carries an on* attribute (${withOn.length})`);
  ok(d.querySelectorAll('img[src="x"]').length === 0, `${name}: no injected <img>`);
  const scripts = [...d.querySelectorAll('script')].filter(s => s.textContent.includes('__pwned=4'));
  ok(scripts.length === 0, `${name}: no injected <script>`);
}

(async () => {
  console.log('HOME');
  let t = await boot(); audit('home', t.w, t.d);
  ok(t.d.getElementById('mainView').textContent.includes('window.__pwned=1'), 'home: hostile text is shown as plain text');
  ok(t.d.querySelector('[data-click="openBlock"]') !== null, 'home: block link uses data-click');
  const link = t.d.querySelector('[data-click="openTx"]');
  link.click(); await new Promise(r => setTimeout(r, 30));
  ok(t.calls.some(c => c.endsWith('q=' + encodeURIComponent(E))), 'home: clicking the tx link searches for the exact hostile id (data, not code)');

  console.log('ADDRESS'); t = await boot(addr);
  t.d.getElementById('searchInput').value = ADDR;
  t.d.getElementById('searchInput').dispatchEvent(new t.w.KeyboardEvent('keydown', { key:'Enter', bubbles:true }));
  await new Promise(r => setTimeout(r, 40)); audit('address', t.w, t.d);
  const tab = [...t.d.querySelectorAll('[data-click="setAddrTab"]')].find(b => b.textContent.startsWith('Token'));
  tab.click(); ok(true, 'address: tab click handled without error');
  const sel = t.d.querySelector('[data-change="setAddrFilter"]'); sel.value = 'IN'; sel.dispatchEvent(new t.w.Event('change', { bubbles:true }));
  ok(t.d.querySelector('[data-change="setAddrFilter"]').value === 'IN', 'address: filter select keeps its value after redraw');
  const copy = t.d.querySelector('[data-click="copyText"]'); copy.click();
  ok(t.w.__copied === E, 'address: Copy button copies the exact value');
  t.d.querySelector('[data-click="downloadCsv"]').click();
  ok(t.w.__csv.split('\n')[1].startsWith('"x\');window.__pwned=1//"'), 'csv: every cell is quoted');
  audit('address (after interaction)', t.w, t.d);

  console.log('TX'); t = await boot(tx); t.d.getElementById('searchInput').value = 'q'; t.d.querySelector('[data-click="doSearch"]').click();
  await new Promise(r => setTimeout(r, 40)); audit('tx', t.w, t.d);
  ok(t.d.getElementById('mainView').textContent.includes('<img src=x onerror'), 'tx: note shown as text');

  console.log('BLOCK'); t = await boot(blk); t.d.getElementById('searchInput').value = '1'; t.d.querySelector('[data-click="doSearch"]').click();
  await new Promise(r => setTimeout(r, 40)); audit('block', t.w, t.d);

  console.log('TOKEN'); t = await boot(tok); t.d.getElementById('searchInput').value = 'MCT'; t.d.querySelector('[data-click="doSearch"]').click();
  await new Promise(r => setTimeout(r, 40)); audit('token overview', t.w, t.d);
  for (const tabName of ['Transfers','Holders','Info','Contract']) {
    [...t.d.querySelectorAll('[data-click="setTokenTab"]')].find(b => b.textContent === tabName).click();
    audit('token ' + tabName, t.w, t.d);
  }
  console.log(failures ? `\n${failures} FAILURE(S)` : '\nALL CHECKS PASSED');
  process.exit(failures ? 1 : 0);
})();
