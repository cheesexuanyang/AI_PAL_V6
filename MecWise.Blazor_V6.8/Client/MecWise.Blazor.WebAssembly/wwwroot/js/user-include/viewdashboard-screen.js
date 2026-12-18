/* The Dashboard item on a screen (step 4, 10-Dec-2026). A form with a Dashboard item gets this file in its include files (the Form
   Builder's Save adds it). The item is the screen's own Literal holding an empty box:
     <div class="vdash-screen" data-vdash-scrn="SCREEN" data-vdash-field="ITEM" data-vdash-click="Y|N"
          data-vdash-onrender="Method" data-vdash-onfilter="Method" style="height:300px">
   This script finds each box (also later ones: tabs, popups), loads the drawing (lib/viewdashboard) once and asks the server by
   screen + item (Agent/DashboardShow): the server reads the view and the saved design itself. Clicking a bar filters the dashboard
   (unless ClickToFilter is off).
   Ad Hoc (10-Dec-2026): a box with data-vdash-from="query" follows the query open on the screen (?QueryType=..&QueryID=..): it also
   sends the query and the screen's values (its filter boxes), and counts again when the screen's Execute is pressed.
   Events: OnAfterRender (first numbers shown) and OnFilterChanged (a filter added or removed) name methods of the screen's program;
   they are called through the screen's .NET object, so the method needs [JSInvokable] and takes one string (JSON):
     { field, view, rows } / { field, filters: [{ chart, text, where }], slider }. The box also raises the DOM event "vdash:filterchanged".
   The slider (17-Dec-2026): an item with Slider on gets a range slider (the server reads the item's settings); the reader's column and
   range go with each count, and OnFilterChanged gets slider: { col, caption, text, min, max, below }. */
(function () {
    'use strict';
    if (window.VDashScreen) { window.VDashScreen.scan(); return; }
    var VER = '20261217a', live = [], loading = null, queued = false;

    function loadDrawing() {
        if (window.ViewDashboard) return Promise.resolve();
        if (loading) return loading;
        loading = new Promise(function (resolve, reject) {
            if (!document.querySelector('link[href^="lib/viewdashboard/viewdashboard.css"]')) {
                var css = document.createElement('link');
                css.rel = 'stylesheet'; css.href = 'lib/viewdashboard/viewdashboard.css?v=' + VER;
                document.head.appendChild(css);
            }
            var js = document.createElement('script');
            js.src = 'lib/viewdashboard/viewdashboard.js?v=' + VER;
            js.onload = function () { resolve(); };
            js.onerror = function () { loading = null; reject(new Error('lib/viewdashboard/viewdashboard.js could not be loaded')); };
            document.head.appendChild(js);
        });
        return loading;
    }

    function post(body) {
        if (!window._sessionInstance) return Promise.reject(new Error('no session'));
        return window._sessionInstance.invokeMethodAsync('PostJsonStringAsync', 'Agent/DashboardShow', JSON.stringify(body)).then(function (s) {
            return s ? JSON.parse(s) : { ok: false, error: 'No answer from the server.' };
        });
    }

    // the screen's instance id: the Literal's element id is "<screen instance>__<item>"
    function instanceOf(host, field) {
        var holder = host.closest('[id$="__' + field + '"]');
        return holder ? holder.id.slice(0, holder.id.length - field.length - 2) : '';
    }
    // ... and its .NET object
    function screenOf(host, field) {
        var fields = window._formFields, id = instanceOf(host, field);
        return id && fields ? fields[id] : null;
    }

    // Ad Hoc (10-Dec-2026): the query open on the screen (?QueryType=..&QueryID=.. in the address) and the screen's values (its filter
    // boxes among them), read from the screen when the dashboard asks; the server uses only the query's own boxes
    function queryOnScreen() {
        var out = { type: '', id: '' }, q = (location.search || '').replace(/^\?/, '').split('&');
        for (var i = 0; i < q.length; i++) {
            var kv = q[i].split('='), k = decodeURIComponent(kv[0] || '').toLowerCase(), v = decodeURIComponent((kv[1] || '').replace(/\+/g, ' '));
            if (k === 'querytype') out.type = v; else if (k === 'queryid') out.id = v;
        }
        return out;
    }
    function screenValues(host, field) {
        var s = screenOf(host, field);
        if (!s || !s.instance) return Promise.resolve({});
        return s.instance.invokeMethodAsync('ScreenJSCallBack', JSON.stringify({ EventType: 'OnGetScreenDataSource' })).then(function (txt) {
            var all = {}, out = {}, n = 0;
            try { all = typeof txt === 'string' ? JSON.parse(txt) : (txt || {}); } catch (e) { all = {}; }
            for (var k in all) {
                var v = all[k];
                if (n < 200 && (typeof v === 'string' || typeof v === 'number' || typeof v === 'boolean') && String(v).length <= 400) { out[k] = v; n++; }
            }
            return out;
        }, function () { return {}; });
    }

    function callScreen(host, field, method, payload) {
        if (!method) return;
        try {
            var inst = screenOf(host, field);
            if (!inst || !inst.instance) { console.warn('Dashboard ' + field + ': ' + method + ' was not called (the screen is not ready).'); return; }
            inst.instance.invokeMethodAsync(method, JSON.stringify(payload)).catch(function (e) {
                console.warn('Dashboard ' + field + ': the screen\'s ' + method + ' could not be called - it needs [JSInvokable] and one string. ' + (e && e.message || e));
            });
        } catch (e) { console.warn('Dashboard ' + field + ': ' + method + ' - ' + (e && e.message || e)); }
    }

    function mount(host) {
        host._vdash = 'starting';
        var d = host.dataset, field = d.vdashField, screen = d.vdashScrn, shown = false;
        host.style.overflow = 'auto';
        loadDrawing().then(function () {
            if (!host.isConnected) return;
            host._vdash = window.ViewDashboard.mount(host, {
                view: '',
                dashboard: null,
                clickToFilter: d.vdashClick !== 'N',
                scrollBox: host,
                fetch: function (req) {
                    // req.wait: "Keep waiting" was pressed after the first try stopped (10-Dec-2026)
                    // req.slider: the reader's slider column and range (17-Dec-2026); the server uses it only when the item has Slider on
                    if (d.vdashFrom !== 'query') return post({ screen: screen, field: field, filters: req.filters, slider: req.slider, wait: !!req.wait });
                    return screenValues(host, field).then(function (vals) {
                        return post({ screen: screen, field: field, filters: req.filters, slider: req.slider, query: queryOnScreen(), params: vals, wait: !!req.wait });
                    });
                },
                onAnswer: function (res) {
                    if (shown || !res || !res.ok || res.empty || res.one) return;
                    shown = true;
                    callScreen(host, field, d.vdashOnrender, { field: field, view: res.view, rows: res.rowsAll });
                },
                onFilterChanged: function (filters, slider) {
                    var payload = { field: field, filters: filters };
                    if (slider) payload.slider = slider;
                    host.dispatchEvent(new CustomEvent('vdash:filterchanged', { bubbles: true, detail: payload }));
                    callScreen(host, field, d.vdashOnfilter, payload);
                }
            });                                                  // mount asks for the first numbers itself
            live.push(host);
        }, function (e) {
            host._vdash = null;
            host.textContent = 'The dashboard cannot be shown: ' + (e && e.message || e);
        });
    }

    function scan() {
        queued = false;
        live = live.filter(function (h) {
            if (h.isConnected) return true;
            try { if (h._vdash && h._vdash.destroy) h._vdash.destroy(); } catch (e) { }
            h._vdash = null;
            return false;
        });
        var boxes = document.querySelectorAll('.vdash-screen[data-vdash-field]');
        for (var i = 0; i < boxes.length; i++) if (!boxes[i]._vdash) mount(boxes[i]);
    }
    function later() { if (!queued) { queued = true; requestAnimationFrame(scan); } }

    new MutationObserver(function (list) {
        for (var i = 0; i < list.length; i++) if (list[i].addedNodes.length || list[i].removedNodes.length) { later(); return; }
    }).observe(document.body, { childList: true, subtree: true });

    // Execute on a screen: its dashboards that follow the query count again with the filter boxes as they are now
    document.addEventListener('click', function (e) {
        var b = e.target && e.target.closest ? e.target.closest('[id*="__btnExecute"]') : null;
        if (!b) return;
        var inst = b.id.slice(0, b.id.indexOf('__btnExecute'));
        setTimeout(function () {
            live.forEach(function (h) {
                if (h.dataset.vdashFrom === 'query' && h._vdash && h._vdash.refresh && instanceOf(h, h.dataset.vdashField) === inst) h._vdash.refresh();
            });
        }, 400);
    }, true);

    window.VDashScreen = { scan: scan };
    scan();
})();
