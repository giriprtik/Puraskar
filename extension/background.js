// Opens IRD's prize form in a new tab, fills it with the bill (ird-fill.js, generated from BillBox's own code),
// and watches for the coupon. The user completes IRD's security check and taps "Generate prize coupon" themselves:
// nothing here bypasses a CAPTCHA, OTP or rate limit. The coupon goes back to the BillBox tab, which saves it.
const IRD_URL = 'https://prize.ird.gov.np/';
let poll = null;

const session = () => chrome.storage.session.get(['irdTab', 'appTab', 'values', 'done']);
const save = v => chrome.storage.session.set(v);

async function fill(tabId, values) {
  await chrome.scripting.executeScript({ target: { tabId }, world: 'MAIN', func: v => { window.__bbValues = v; }, args: [values] });
  await chrome.scripting.executeScript({ target: { tabId }, world: 'MAIN', files: ['ird-fill.js'] });
}

async function finish(coupon) {
  clearInterval(poll); poll = null;
  const s = await session();
  if (s.done) return;
  await save({ done: true });
  if (s.appTab != null) {
    chrome.tabs.sendMessage(s.appTab, { type: 'result', coupon }).catch(() => {});
    if (coupon) chrome.tabs.update(s.appTab, { active: true }).catch(() => {});
  }
}

function startPolling(tabId) {
  clearInterval(poll);
  poll = setInterval(async () => {
    try {
      const [r] = await chrome.scripting.executeScript({ target: { tabId }, world: 'MAIN', func: () => (window.__bb && window.__bb.coupon) || '' });
      const c = r?.result;
      if (typeof c === 'string' && /^\d{12}$/.test(c)) {
        await chrome.scripting.executeScript({ target: { tabId }, world: 'MAIN', args: [c],
          func: c => window.__bb && window.__bb.status && window.__bb.status('Saved in BillBox ✓ Coupon ' + c + '. Closing this tab…') });
        await finish(c);
        setTimeout(() => chrome.tabs.remove(tabId).catch(() => {}), 2500);
      }
    } catch { /* page is loading or navigating; try again */ }
  }, 1500);
}

chrome.runtime.onMessage.addListener((msg, sender) => {
  if (msg?.type !== 'open' || !sender.tab) return;
  chrome.tabs.create({ url: IRD_URL, active: true, index: sender.tab.index + 1 }, tab => {
    save({ irdTab: tab.id, appTab: sender.tab.id, values: msg.values, done: false });
    startPolling(tab.id);
  });
});

// Fill after every page load in the IRD tab (IRD may reload or move between pages).
chrome.tabs.onUpdated.addListener(async (tabId, info) => {
  if (info.status !== 'complete') return;
  const s = await session();
  if (tabId !== s.irdTab || s.done) return;
  try { await fill(tabId, s.values); } catch { /* not IRD's page (e.g. an error page) */ }
  if (!poll) startPolling(tabId);
});

chrome.tabs.onRemoved.addListener(async tabId => {
  const s = await session();
  if (tabId === s.irdTab && !s.done) await finish('');
});
