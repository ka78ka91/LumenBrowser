namespace LumenBrowser;

/// <summary>
/// 注入到网页里的三段桥接脚本：右键手势、密码填充、页面翻译。
/// 它们只通过 postMessage 与宿主通信，不直接访问本机资源。
/// </summary>
public static class BridgeScripts
{
    public const string Gesture = """
        (function () {
          if (window.__lumenGesture) return;
          window.__lumenGesture = true;

          var active = false, moved = false, start = null, pts = [], cv = null, g = null;
          function post(m) { try { window.chrome.webview.postMessage(m); } catch (e) {} }
          function dist(a, b) { return Math.hypot(b.x - a.x, b.y - a.y); }

          function ensureCanvas() {
            if (cv) return;
            cv = document.createElement('canvas');
            cv.style.cssText = 'position:fixed;left:0;top:0;width:100%;height:100%;pointer-events:none;z-index:2147483647';
            cv.width = window.innerWidth; cv.height = window.innerHeight;
            document.documentElement.appendChild(cv);
            g = cv.getContext('2d');
            g.strokeStyle = 'rgba(42,111,235,.9)';
            g.lineWidth = 3; g.lineCap = 'round'; g.lineJoin = 'round';
          }
          function draw() {
            ensureCanvas();
            g.clearRect(0, 0, cv.width, cv.height);
            g.beginPath();
            for (var i = 0; i < pts.length; i++) {
              if (i === 0) g.moveTo(pts[i].x, pts[i].y);
              else g.lineTo(pts[i].x, pts[i].y);
            }
            g.stroke();
          }
          function clearCanvas() {
            if (cv) { g.clearRect(0, 0, cv.width, cv.height); }
          }
          function dir(a, b) {
            var dx = b.x - a.x, dy = b.y - a.y;
            if (Math.hypot(dx, dy) < 24) return '';
            var ang = Math.atan2(dy, dx) * 180 / Math.PI;
            if (ang >= -22.5 && ang < 22.5) return 'R';
            if (ang >= 22.5 && ang < 67.5) return 'DR';
            if (ang >= 67.5 && ang < 112.5) return 'D';
            if (ang >= 112.5 && ang < 157.5) return 'DL';
            if (ang >= 157.5 || ang < -157.5) return 'L';
            if (ang >= -157.5 && ang < -112.5) return 'UL';
            if (ang >= -112.5 && ang < -67.5) return 'U';
            return 'UR';
          }
          function classify() {
            if (pts.length < 2) return '';
            var s = pts[0], e = pts[pts.length - 1];
            var dx = e.x - s.x, dy = e.y - s.y;
            var total = Math.hypot(dx, dy);
            if (total < 45) return '';

            var maxDev = 0, split = -1;
            for (var i = 1; i < pts.length - 1; i++) {
              var px = pts[i].x - s.x, py = pts[i].y - s.y;
              var dev = Math.abs(dx * py - dy * px) / total;
              if (dev > maxDev) { maxDev = dev; split = i; }
            }
            if (maxDev > 26 && split > 0) {
              var m = pts[split];
              var a = dir(s, m), b = dir(m, e);
              if (a && b && dist(s, m) > 32 && dist(m, e) > 32) return a + b;
            }
            return dir(s, e);
          }

          window.addEventListener('mousedown', function (e) {
            if (e.button !== 2) return;
            active = true; moved = false;
            start = { x: e.clientX, y: e.clientY };
            pts = [start];
          }, true);

          window.addEventListener('mousemove', function (e) {
            if (!active) return;
            pts.push({ x: e.clientX, y: e.clientY });
            if (dist(start, pts[pts.length - 1]) > 12) moved = true;
            if (moved) draw();
          }, true);

          window.addEventListener('contextmenu', function (e) {
            // 原生菜单在 WPF 侧已关闭；这里收集上下文信息，等 mouseup 再决定是否弹自绘菜单
            e.preventDefault();
            var target = e.target;
            var a = target && target.closest ? target.closest('a') : null;
            var sel = (window.getSelection() || '').toString();
            var editable = !!(target && (target.isContentEditable ||
              /INPUT|TEXTAREA|SELECT/.test(target.tagName || '')));
            post('ctx|' + JSON.stringify({
              x: e.clientX, y: e.clientY,
              text: sel.slice(0, 300),
              link: a ? a.href : '',
              editable: editable
            }));
          }, true);

          window.addEventListener('mouseup', function (e) {
            if (e.button !== 2 || !active) return;
            active = false;
            clearCanvas();
            if (moved) {
              var code = classify();
              if (code) post('gesture|' + code);
            } else {
              post('ctxshow|');
            }
            pts = [];
          }, true);

          window.addEventListener('blur', function () {
            active = false; clearCanvas(); pts = [];
          }, true);
        })();
        """;

    public const string Password = """
        (function () {
          if (window.__lumenPw) return;
          window.__lumenPw = true;

          function post(m) { try { window.chrome.webview.postMessage(m); } catch (e) {} }
          function fields() {
            var pw = document.querySelector('input[type="password"]');
            if (!pw) return null;
            var all = document.querySelectorAll('input');
            var user = null;
            for (var i = 0; i < all.length; i++) {
              var el = all[i];
              if (el.type === 'password') continue;
              var tag = ((el.name || '') + ' ' + (el.id || '') + ' ' + (el.type || '')).toLowerCase();
              if (/user|login|account|email|name/.test(tag)) { user = el; break; }
            }
            if (!user) {
              for (var j = 0; j < all.length; j++) {
                if (all[j].type === 'text' || all[j].type === 'email') { user = all[j]; break; }
              }
            }
            return user ? { user: user, pw: pw } : null;
          }

          var asked = false;
          function maybeAsk() {
            if (asked || !fields()) return;
            asked = true;
            post('pw|request|' + location.origin);
          }
          window.addEventListener('DOMContentLoaded', function () { setTimeout(maybeAsk, 500); });
          setInterval(maybeAsk, 1800);

          window.addEventListener('submit', function () {
            var f = fields();
            if (!f) return;
            var u = (f.user.value || '').trim();
            var p = f.pw.value || '';
            if (u && p) {
              post('pw|save|' + location.origin + '|' + encodeURIComponent(u) + '|' + encodeURIComponent(p));
            }
          }, true);

          window.addEventListener('__lumenFill', function (e) {
            var f = fields();
            if (!f || !e.detail) return;
            if (e.detail.u) f.user.value = e.detail.u;
            if (e.detail.p) f.pw.value = e.detail.p;
            [f.user, f.pw].forEach(function (el) {
              el.dispatchEvent(new Event('input', { bubbles: true }));
              el.dispatchEvent(new Event('change', { bubbles: true }));
            });
          });
        })();
        """;

    public const string Translation = """
        (function () {
          if (window.__lumenTrans) return;
          window.__lumenTrans = true;
          var skip = { SCRIPT: 1, STYLE: 1, NOSCRIPT: 1, TEMPLATE: 1, SVG: 1, IFRAME: 1, OPTION: 1 };

          function walker() {
            return document.createTreeWalker(
              document.body || document.documentElement, NodeFilter.SHOW_TEXT, null, false);
          }
          function root() { return document.body || document.documentElement; }

          window.__lumenGetTexts = function () {
            var out = [], w = walker();
            while (w.nextNode()) {
              var n = w.currentNode;
              var t = (n.nodeValue || '').trim();
              if (t.length < 2 || t.length > 450) continue;
              var p = n.parentElement;
              if (!p || skip[p.tagName]) continue;
              try {
                var st = getComputedStyle(p);
                if (st.display === 'none' || st.visibility === 'hidden') continue;
              } catch (e) {}
              if (n.__lumenOrig === undefined) n.__lumenOrig = n.nodeValue;
              if (n.__lumenIdx === undefined) n.__lumenIdx = out.length;
              out.push({ i: n.__lumenIdx, t: t });
            }
            return out;
          };

          window.__lumenApply = function (pairs) {
            var map = {}, i;
            for (i = 0; i < pairs.length; i++) map[pairs[i][0]] = pairs[i][1];
            var w = walker();
            while (w.nextNode()) {
              var n = w.currentNode;
              if (n.__lumenIdx !== undefined && map[n.__lumenIdx] !== undefined) {
                n.nodeValue = map[n.__lumenIdx];
              }
            }
          };

          window.__lumenRestore = function () {
            var w = walker();
            while (w.nextNode()) {
              var n = w.currentNode;
              if (n.__lumenOrig !== undefined) n.nodeValue = n.__lumenOrig;
            }
          };
        })();
        """;
}
