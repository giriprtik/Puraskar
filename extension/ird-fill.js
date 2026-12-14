// Generated from client/src/lib/ird.ts by client/scripts/build-extension.mjs. Do not edit by hand.
// Runs on prize.ird.gov.np: fills the bill form from window.__bbValues and watches for the 12-digit coupon.
function injected(V) {
  var w = window;
  var S = w.__bb || (w.__bb = { coupon: "" });
  S.v = V;
  if (S.ready) {
    S.fill(false);
    return "refreshed";
  }
  S.ready = true;
  var RULES = [
    ["billNo", /(bill\s*no|bill\s*number|invoice|बिल\s*(नं|नम्बर)|बीजक)/i, /(date|मिति|amount|रकम|total|upload|photo|image|फोटो)/i],
    ["pan", /(\bpan\b|प्यान|पान|स्थायी\s*लेखा|seller|विक्रेता)/i, /(buyer|ग्राहक|(?<!वि)क्रेता|खरिद\s*कर्ता)/i],
    ["amount", /(amount|total|रकम|जम्मा)/i],
    ["date", /(date|मिति)/i],
    ["mobile", /(mobile|phone|contact|मोबाइल|मोबाईल|सम्पर्क|फोन)/i],
    ["address", /(address|ठेगाना)/i],
    ["name", /(name|नाम)/i, /(seller|shop|पसल|विक्रेता|user\s*name|login|company|फर्म)/i]
  ];
  var CASH = /^\s*(cash|नगद)\s*$/i;
  function text(el) {
    return (el && (el.innerText || el.textContent) || "").replace(/\s+/g, " ").trim();
  }
  function describe(el) {
    var parts = [el.getAttribute("aria-label"), el.getAttribute("placeholder"), el.name, el.id, el.getAttribute("formcontrolname")];
    if (el.id) {
      var l = document.querySelector('label[for="' + CSS.escape(el.id) + '"]');
      if (l) parts.push(text(l));
    }
    var lab = el.closest("label");
    if (lab) parts.push(text(lab));
    var p = el.parentElement, hops = 0;
    while (p && hops < 3) {
      var t2 = text(p);
      if (t2 && t2.length < 80) {
        parts.push(t2);
        break;
      }
      var prev = p.previousElementSibling;
      if (prev && text(prev).length < 60) {
        parts.push(text(prev));
        break;
      }
      p = p.parentElement;
      hops++;
    }
    return parts.filter(Boolean).join(" | ");
  }
  function visible(el) {
    var r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0 && getComputedStyle(el).visibility !== "hidden";
  }
  function setVal(el, val) {
    var proto = el.tagName === "TEXTAREA" ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
    Object.getOwnPropertyDescriptor(proto, "value").set.call(el, val);
    ["input", "change", "blur"].forEach(function(t2) {
      el.dispatchEvent(new Event(t2, { bubbles: true }));
    });
    el.style.outline = "2px solid #2e9b4f";
    el.style.outlineOffset = "1px";
  }
  function valueFor(key, el) {
    var v = S.v;
    if (key === "date") return el.type === "date" ? v.date : /\d{4}\/\d{2}/.test(el.placeholder || "") && v.dateBs ? v.dateBs : v.date;
    return v[key];
  }
  function niceDate(iso) {
    var p = String(iso).split("-"), M = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    return p.length === 3 ? M[+p[1] - 1] + " " + p[2] + ", " + p[0] : iso;
  }
  function pickCash() {
    var radios = Array.prototype.slice.call(document.querySelectorAll("input[type=radio]"));
    for (var i = 0; i < radios.length; i++) {
      var r = radios[i];
      if (CASH.test(r.value || "") || CASH.test(text(r.closest("label") || r.parentElement))) {
        if (!r.checked) {
          r.click();
          return 1;
        }
        return 0;
      }
    }
    var cards = Array.prototype.slice.call(document.querySelectorAll("[role=radio],button,label,div,span"));
    for (var j = 0; j < cards.length; j++) {
      var c = cards[j];
      if (c.closest("#bbx") || !visible(c) || !CASH.test(text(c))) continue;
      var target = c.closest("[role=radio],button,label") || c;
      if (target.getAttribute("aria-checked") === "true" || target.dataset.bbCash) return 0;
      target.dataset.bbCash = "1";
      target.click();
      return 1;
    }
    return 0;
  }
  var AD_M = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];
  var AD_FULL = ["january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december"];
  var BS_M = [
    /(baisa?kh|बैशाख|वैशाख)/i,
    /(jesth?a?|jeth|जेठ|जेष्ठ)/i,
    /(asar|asadh|ashadh|असार|आषाढ)/i,
    /(shrawan|saun|srawan|साउन|श्रावण)/i,
    /(bhadra|bhadau|भदौ|भाद्र)/i,
    /(asoj|ashwin|असोज|आश्विन)/i,
    /(kartik|कार्तिक|कात्तिक)/i,
    /(mangsir|मंसिर|मङ्सिर)/i,
    /(poush|push|paush|पुस|पौष)/i,
    /(magh|माघ)/i,
    /(fagun|falgun|phalgun|फागुन|फाल्गुन)/i,
    /(chait|चैत)/i
  ];
  function digits(t2) {
    return String(t2).replace(/[०-९]/g, function(c) {
      return String("\u0966\u0967\u0968\u0969\u096A\u096B\u096C\u096D\u096E\u096F".indexOf(c));
    });
  }
  function fire(el) {
    ["pointerdown", "mousedown", "pointerup", "mouseup"].forEach(function(t2) {
      el.dispatchEvent(new MouseEvent(t2, { bubbles: true, cancelable: true }));
    });
    el.click();
  }
  function popupFor(el) {
    var all = Array.prototype.slice.call(document.querySelectorAll('[role=dialog],[role=grid],table,[class*="calendar" i],[class*="picker" i],[class*="datepicker" i],[class*="popover" i]')).filter(function(p) {
      if (!visible(p) || p.contains(el) || p.closest("#bbx")) return false;
      return Array.prototype.slice.call(p.querySelectorAll("*")).some(function(c) {
        return digits(text(c)) === "15";
      });
    });
    return all.filter(function(p) {
      return !all.some(function(q) {
        return q !== p && q.contains(p);
      });
    })[0] || null;
  }
  function shownMonth(p, bs) {
    var t2 = digits(text(p)), m;
    if (bs) {
      for (var i = 0; i < 12; i++) {
        var r = new RegExp(BS_M[i].source + "[^0-9]{0,12}(\\d{4})", "i");
        if (m = t2.match(r)) return { y: +m[m.length - 1], m: i };
      }
      return null;
    }
    m = t2.match(/(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\.?,?\s*(\d{4})/i);
    if (m) return { y: +m[2], m: AD_M.indexOf(m[1].toLowerCase()) };
    m = t2.match(/(\d{4})\s*[-\/.年]?\s*(\d{1,2})\s*月?/);
    return m && +m[2] >= 1 && +m[2] <= 12 ? { y: +m[1], m: +m[2] - 1 } : null;
  }
  function setSelects(p, y, m) {
    var changed = false;
    Array.prototype.slice.call(p.querySelectorAll("select")).forEach(function(sel) {
      var opts = Array.prototype.slice.call(sel.options), want = -1;
      opts.forEach(function(o, i) {
        if (digits(o.text).trim() === String(y) || o.value === String(y)) want = i;
      });
      if (want < 0 && opts.length >= 12 && opts.length <= 13) want = opts.length === 12 ? m : m + 1;
      if (want >= 0 && sel.selectedIndex !== want) {
        sel.selectedIndex = want;
        sel.dispatchEvent(new Event("change", { bubbles: true }));
        changed = true;
      }
    });
    return changed;
  }
  function arrow(p, next) {
    var re = next ? /(next|›|»|>|right|forward|अर्को|पछिल्लो)/i : /(prev|‹|«|<|left|back|अघिल्लो)/i;
    var btns = Array.prototype.slice.call(p.querySelectorAll("button,[role=button],a,span,i,svg"));
    for (var i = 0; i < btns.length; i++) {
      var b = btns[i], d = [b.getAttribute("aria-label"), b.getAttribute("title"), typeof b.className === "string" ? b.className : b.getAttribute("class") || "", text(b).length < 3 ? text(b) : ""].join(" ");
      if (re.test(d) && !/(super|year|decade|today|close)/i.test(d) && visible(b)) return b.closest("button,[role=button],a") || b;
    }
    return null;
  }
  function dayCell(p, y, m, d, iso, bs) {
    var exact = Array.prototype.slice.call(p.querySelectorAll("[title],[data-date],[data-day],[data-value],[aria-label]")).filter(function(c) {
      var a = [c.getAttribute("title"), c.getAttribute("data-date"), c.getAttribute("data-day"), c.getAttribute("data-value")];
      if (a.indexOf(iso) >= 0) return true;
      var l = c.getAttribute("aria-label") || "";
      return !bs && new RegExp(AD_FULL[m] + "\\s+0?" + d + "(st|nd|rd|th)?,?\\s+" + y, "i").test(l);
    })[0];
    if (exact) return exact;
    var OUT = /(outside|other|adjacent|disabled|not-in-view|prev-month|next-month|old|new\b|muted)/i;
    var cells = Array.prototype.slice.call(p.querySelectorAll("button,td,[role=gridcell],div,span,a")).filter(function(c) {
      if (digits(text(c)) !== String(d) || !visible(c)) return false;
      if (Array.prototype.slice.call(c.children).some(function(k) {
        return digits(text(k)) === String(d);
      })) return false;
      for (var n = c, hops = 0; n && n !== p && hops < 3; n = n.parentElement, hops++) {
        var cls = typeof n.className === "string" ? n.className : "";
        if (OUT.test(cls) || n.getAttribute("aria-disabled") === "true" || n.disabled || n.hasAttribute("data-outside")) return false;
      }
      return true;
    });
    return cells[0] || null;
  }
  function shownDate(el) {
    return el.tagName === "INPUT" || el.tagName === "TEXTAREA" ? el.value : text(el);
  }
  function pickDate(el, done) {
    var iso = S.v.date, bsTxt = S.v.dateBs || "";
    var a = String(iso).split("-"), tries = 0, opens = 0, before = shownDate(el);
    function open() {
      opens++;
      if (el.getAttribute("aria-expanded") === "true") return;
      el.focus();
      fire(el);
      var btn = el.tagName !== "BUTTON" && el.parentElement && el.parentElement.querySelector('button,[class*="icon" i]');
      if (opens > 1 && btn) fire(btn);
    }
    function step() {
      var p = popupFor(el);
      if (!p) {
        if (opens < 3) {
          open();
          setTimeout(step, 400);
        } else done(false, "no calendar opened");
        return;
      }
      var bs = BS_M.some(function(r) {
        return r.test(text(p));
      }) && !/(jan|feb|mar|apr|jun|jul|aug|sep|oct|nov|dec)[a-z]*\.?\s*\d{4}/i.test(text(p));
      var b = bs ? String(bsTxt).split(/[\/-]/) : a;
      if (bs && b.length !== 3) {
        done(false, "calendar is in BS but the bill has no BS date");
        return;
      }
      var y = +b[0], m = +b[1] - 1, d = +b[2];
      if (setSelects(p, y, m)) {
        setTimeout(step, 250);
        return;
      }
      var cur = p.querySelector("select") ? null : shownMonth(p, bs);
      if (cur) {
        var diff = y * 12 + m - (cur.y * 12 + cur.m);
        if (diff !== 0) {
          if (tries++ > 60) {
            done(false, "could not reach the month");
            return;
          }
          var btn = arrow(p, diff > 0);
          if (!btn) {
            done(false, "no month arrows");
            return;
          }
          fire(btn);
          setTimeout(step, 180);
          return;
        }
      }
      var cell = dayCell(p, y, m, d, iso, bs);
      if (!cell) {
        done(false, "day not clickable (IRD may not allow this date)");
        return;
      }
      fire(cell);
      setTimeout(function() {
        var now = shownDate(el);
        done(!!now && (now !== before || now === niceDate(iso)));
      }, 450);
    }
    open();
    setTimeout(step, 400);
  }
  function doDate(el, val, skipped) {
    if (S.dateState === "busy" || S.dateState === "ok") return;
    if (S.dateState === "failed") {
      skipped.push("date");
      return;
    }
    var now = shownDate(el);
    if (now === niceDate(S.v.date) || now === S.v.date) {
      S.dateState = "ok";
      return;
    }
    S.dateState = "busy";
    pickDate(el, function(ok, why) {
      if (!ok && el.tagName === "INPUT" && el.readOnly) {
        var want = /^[A-Z][a-z]{2} \d{2}, \d{4}$/.test(el.value) ? niceDate(S.v.date) : /^\d{4}-\d{2}-\d{2}$/.test(el.value) ? S.v.date : "";
        if (want) {
          el.removeAttribute("readonly");
          setVal(el, want);
          el.setAttribute("readonly", "");
          ok = el.value === want;
        }
      } else if (!ok && el.tagName === "INPUT") {
        setVal(el, String(val));
        ok = !!el.value;
      }
      S.dateState = ok ? "ok" : "failed";
      S.dateWhy = why || "";
      el.style.outline = ok ? "2px solid #2e9b4f" : "2px solid #e0a000";
      el.style.outlineOffset = "1px";
      if (ok) S.count = (S.count || 0) + 1;
      el.blur();
      document.body.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
      S.fill(false);
    });
  }
  function dateTrigger() {
    var c = Array.prototype.slice.call(document.querySelectorAll('.nepali-date-trigger, button[aria-haspopup="dialog"], [role=combobox][aria-haspopup="dialog"]'));
    return c.filter(function(b) {
      return visible(b) && !b.closest("#bbx") && (/nepali-date-trigger/.test(b.className) || /(date|मिति)/i.test((b.getAttribute("aria-label") || "") + " " + describe(b)));
    })[0] || null;
  }
  S.fill = function(force) {
    if (force && S.dateState === "failed") S.dateState = "";
    var n = 0, used = {}, skipped = [];
    var trig = dateTrigger();
    if (trig && S.v.date) {
      used.date = true;
      doDate(trig, S.v.date, skipped);
    }
    var els = Array.prototype.slice.call(document.querySelectorAll("input, textarea")).filter(function(el) {
      return visible(el) && !el.disabled && !/^(hidden|submit|button|checkbox|radio|file|password|search)$/i.test(el.type || "") && !el.closest("#bbx");
    });
    els.forEach(function(el) {
      var d = describe(el);
      if (!d) return;
      for (var i = 0; i < RULES.length; i++) {
        var key = RULES[i][0], ex = RULES[i][2];
        if (used[key]) continue;
        if (!RULES[i][1].test(d) || ex && ex.test(d)) continue;
        used[key] = true;
        var val = valueFor(key, el);
        if (!val) break;
        if (el.readOnly || key === "date" && el.type !== "date") {
          if (key === "date") doDate(el, val, skipped);
          break;
        }
        if (force || !el.value) {
          setVal(el, String(val));
          n++;
        }
        break;
      }
    });
    n += pickCash();
    S.count = (S.count || 0) + n;
    if (n > 0 && !S.folded) {
      S.folded = true;
      box.classList.add("min");
      var hb = box.querySelector("#bbh");
      if (hb) hb.textContent = "Show BillBox details";
    }
    if (!S.coupon) status(S.count ? "Filled " + S.count + " field" + (S.count > 1 ? "s" : "") + " (green)." + (skipped.indexOf("date") >= 0 ? " Pick the bill date yourself: " + niceDate(S.v.date) + (S.v.dateBs ? " (" + S.v.dateBs + " BS)" : "") + "." : S.dateState === "ok" ? " Check the bill date shows " + niceDate(S.v.date) + "." : S.dateState === "busy" ? " Setting the bill date\u2026" : "") + ` Check them, complete IRD's human check, then tap "Generate prize coupon".` : "Fields fill when the bill form appears.");
    return n;
  };
  function pageText() {
    var out = [], w2 = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT), n;
    var SKIP = 'select,option,script,style,textarea,#bbx,[role=grid],[role=dialog],[class*="picker" i],[class*="calendar" i]';
    while (n = w2.nextNode()) {
      var p = n.parentElement;
      if (p && !p.closest(SKIP) && n.nodeValue.trim()) out.push(n.nodeValue.trim());
    }
    return digits(out.join(" "));
  }
  function findCoupon() {
    if (S.dateState === "busy") return;
    var t2 = pageText();
    var m = t2.match(/(coupon|कुपन)[^0-9]{0,60}(\d[\d\s\-]{10,20}\d)/i) || t2.match(/(?:^|\D)(\d{4}[\s\-]?\d{4}[\s\-]?\d{4}|\d{3}[\s\-]\d{3}[\s\-]\d{3}[\s\-]\d{3})(?:\D|$)/);
    if (!m) return;
    var raw = (m[2] || m[1]).replace(/\D/g, "");
    if (/^((19|20)\d\d){3}$/.test(raw)) return;
    if (raw.length === 12 && raw !== String(S.v.mobile) && raw !== String(S.v.billNo) && S.coupon !== raw) {
      S.coupon = raw;
      status("Coupon " + raw + " found. Saving it in BillBox\u2026");
    }
  }
  var css = "#bbx{position:fixed;left:8px;right:8px;bottom:8px;z-index:2147483647;background:#fff;color:#1d1a16;border-radius:16px;box-shadow:0 10px 40px rgba(0,0,0,.35);font:14px/1.4 -apple-system,system-ui,sans-serif;padding:12px;max-height:46vh;overflow:auto}#bbx b.t{display:flex;align-items:center;gap:8px;font-size:15px}#bbx b.t i{width:22px;height:22px;border-radius:6px;background:#c8102e;display:inline-block}#bbx .r{display:flex;justify-content:space-between;gap:10px;padding:7px 0;border-bottom:1px solid #eee}#bbx .r span{color:#6b645a}#bbx .r code{font:600 14px ui-monospace,monospace;user-select:all;-webkit-user-select:all}#bbx .s{margin:8px 0;padding:8px 10px;border-radius:10px;background:#fdf1d8;color:#8a5a00}#bbx .s.ok{background:#e2f3ea;color:#1f7a4d}#bbx button{font:700 14px system-ui;border:0;border-radius:10px;padding:10px 12px;margin:4px 6px 0 0}#bbx .p{background:#c8102e;color:#fff}#bbx .g{background:#eee;color:#333}#bbx.min .r,#bbx.min .p{display:none}#bbx.min{padding:8px 12px}#bbx.min .s{margin:6px 0 2px}";
  var st = document.createElement("style");
  st.textContent = css;
  document.documentElement.appendChild(st);
  var box = document.createElement("div");
  box.id = "bbx";
  function esc(s) {
    return String(s).replace(/[<>&"]/g, "");
  }
  function render() {
    var v = S.v, rows = [["Bill no.", v.billNo], ["Seller PAN", v.pan], ["Bill date", niceDate(v.date) + (v.dateBs ? " (" + v.dateBs + " BS)" : "")], ["Billed total", v.amount], ["Payment", "Cash"], ["Name", v.name], ["Mobile", v.mobile], ["Address", v.address]];
    box.innerHTML = '<b class="t"><i></i>BillBox \xB7 your bill details</b><div class="s" id="bbs"></div>' + rows.filter(function(r) {
      return r[1];
    }).map(function(r) {
      return '<div class="r"><span>' + r[0] + "</span><code>" + esc(r[1]) + "</code></div>";
    }).join("") + '<button class="p" id="bbf">Fill the form</button><button class="g" id="bbh">Hide</button>';
    box.querySelector("#bbf").onclick = function() {
      S.fill(true);
    };
    box.querySelector("#bbh").onclick = function() {
      box.classList.toggle("min");
      this.textContent = box.classList.contains("min") ? "Show BillBox details" : "Hide";
    };
  }
  function status(msg) {
    var s = box.querySelector("#bbs");
    if (s) {
      s.textContent = msg;
      s.className = "s" + (S.coupon ? " ok" : "");
    }
  }
  S.status = status;
  render();
  (document.body || document.documentElement).appendChild(box);
  if (document.body) document.body.style.paddingBottom = "50vh";
  var t = null;
  new MutationObserver(function() {
    clearTimeout(t);
    t = setTimeout(function() {
      if (!document.getElementById("bbx")) document.body.appendChild(box);
      S.fill(false);
      findCoupon();
    }, 400);
  }).observe(document.documentElement, { childList: true, subtree: true });
  setTimeout(function() {
    S.fill(false);
    findCoupon();
  }, 600);
  return "ok";
}
injected(window.__bbValues);
