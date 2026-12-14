// Runs on plain-http pages, because BillBox is served from your own computer at whatever address you open it with
// (localhost, 127.0.0.1, or the Mac's network address such as 192.168.1.20:5080). It does nothing unless the page is
// BillBox (it carries <meta name="application-name" content="BillBox">). Then it tells the page the helper is
// installed and passes messages between the page and the extension, reacting only to the BillBox page itself.
(function () {
  const isBillBox = () => !!document.querySelector('meta[name="application-name"][content="BillBox"]');
  function start() {
    document.documentElement.dataset.billboxExt = '1';
    window.addEventListener('message', e => {
      if (e.source !== window || e.data?.type !== 'bb-ird-open') return;
      chrome.runtime.sendMessage({ type: 'open', values: e.data.values });
    });
    chrome.runtime.onMessage.addListener(msg => {
      if (msg?.type === 'result') window.postMessage({ type: 'bb-ird-result', coupon: msg.coupon || '' }, location.origin);
    });
  }
  // The meta tag is in <head>, ahead of the app's scripts, so this runs before BillBox checks for the helper.
  if (isBillBox()) { start(); return; }
  const obs = new MutationObserver(() => {
    if (isBillBox()) { obs.disconnect(); start(); }
    else if (document.body) obs.disconnect();   // head is done and it isn't BillBox: stay out of the way
  });
  obs.observe(document.documentElement, { childList: true, subtree: true });
})();
