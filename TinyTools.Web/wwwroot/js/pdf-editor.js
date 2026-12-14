// Drives /pdf-editor: pdf.js renders the uploaded PDF page-by-page and a DOM
// overlay on top lets the user place/move/resize form elements (text fields,
// checkboxes, radio options, dropdowns), sticky notes and page text, edit
// their properties, and download the edited PDF via fetch+FormData (same
// pattern as resize.js — the server-rendered form carries the antiforgery
// token). Coordinates are PDF points in the page's unrotated user space
// (bottom-left origin); pdf.js viewports convert both ways.
//
// Element geometry convention (matches the server's ValidatePlacement):
// (x, y) is the element box's BOTTOM-LEFT corner and the box extends up and
// right by (w, h). Page text stacks its lines upward from that corner.
import * as pdfjsLib from '../lib/pdfjs/pdf.min.mjs';

pdfjsLib.GlobalWorkerOptions.workerSrc =
    new URL('../lib/pdfjs/pdf.worker.min.mjs', import.meta.url).href;
const PDFJS_BASE = new URL('../lib/pdfjs/', import.meta.url).href;

(function () {
    'use strict';

    var form = document.getElementById('pdfEditorForm');
    if (!form) {
        return;
    }
    var data = JSON.parse(document.getElementById('editorData').textContent);

    var uploadPanel = document.getElementById('uploadPanel');
    var editorPanel = document.getElementById('editorPanel');
    var fileInput = document.getElementById('fileInput');
    var uploadHint = document.getElementById('uploadHint');
    var errorBox = document.getElementById('editorError');
    var successBox = document.getElementById('editorSuccess');
    var canvas = document.getElementById('pageCanvas');
    var pageWrap = document.getElementById('pageWrap');
    var overlay = document.getElementById('overlay');
    var stage = document.getElementById('stage');
    var propsTitle = document.getElementById('propsTitle');
    var propsBody = document.getElementById('propsBody');
    var elementsField = document.getElementById('elementsField');
    var downloadBtn = document.getElementById('downloadBtn');
    var downloadLabel = downloadBtn.querySelector('.bar-label');
    var pageInfo = document.getElementById('pageInfo');
    var zoomLabel = document.getElementById('zoomReset');
    var gridLayer = document.getElementById('gridLayer');
    var gridToggle = document.getElementById('gridToggle');

    // Grid pitch in PDF points (the overlay + snap math share it) and the
    // element snap/align threshold in CSS pixels (converted to user units
    // per drag via the current scale).
    var GRID_SIZE = 10;
    var SNAP_PX = 6;

    var PDFJS_OPTIONS = {
        cMapUrl: PDFJS_BASE + 'cmaps/',
        standardFontDataUrl: PDFJS_BASE + 'standard_fonts/',
        wasmUrl: PDFJS_BASE + 'wasm/',
    };

    var KIND_LABELS = {
        'text-field': 'Text field',
        checkbox: 'Checkbox',
        radio: 'Radio option',
        dropdown: 'Dropdown',
        note: 'Sticky note',
        'page-text': 'Page text',
    };

    // Default box sizes per kind (points). Notes start at the classic
    // 24x24 annotation-icon size but are resizable. Page text gets a
    // starting estimate that is re-derived from its text/font size.
    var KIND_DEFAULTS = {
        'text-field': { w: 200, h: 22 },
        checkbox: { w: 16, h: 16 },
        radio: { w: 16, h: 16 },
        dropdown: { w: 140, h: 20 },
        note: { w: 24, h: 24 },
        'page-text': { w: 80, h: 18 },
    };

    // Every placed kind carries a user-resizable box except page text,
    // which sizes itself from its content.
    var RESIZABLE = {
        'text-field': true, checkbox: true, radio: true, dropdown: true,
        note: true,
    };

    var CHECK_SVG =
        '<svg viewBox="0 0 10 10" aria-hidden="true">' +
        '<path d="M1.5 5.4 L4 8 L8.5 1.6" fill="none" stroke="currentColor" ' +
        'stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"/></svg>';

    var state = {
        file: null,        // the File being edited (uploaded on download)
        pdf: null,         // pdf.js PDFDocumentProxy
        pageCount: 0,
        page: 1,           // 1-based current page
        scale: 1,          // zoom multiplier
        tool: 'select',
        elements: [],      // client element objects (see createElement)
        nextId: 1,
        selectedId: null,
        pdfPage: null,     // current pdf.js page proxy
        view: null,        // current page's unrotated [x1, y1, x2, y2]
        views: {},         // 1-based page number -> unrotated [x1, y1, x2, y2]
        cssViewport: null, // viewport at CSS scale (coordinate math)
        renderToken: 0,    // guards against out-of-order async renders
        grid: false,       // grid overlay + grid snapping on/off
    };

    var drag = null; // active pointer interaction (see overlay listeners)

    // ---------------------------------------------------------------- utils

    function clamp(value, min, max) {
        return Math.min(Math.max(value, min), max);
    }

    function round2(value) {
        return Math.round(value * 100) / 100;
    }

    function elementById(id) {
        return state.elements.find(function (el) { return el.id === id; }) || null;
    }

    function showError(message) {
        errorBox.textContent = message;
        errorBox.classList.remove('d-none');
        successBox.classList.add('d-none');
    }

    function showSuccess(message) {
        successBox.textContent = message;
        successBox.classList.remove('d-none');
        errorBox.classList.add('d-none');
    }

    function hideMessages() {
        errorBox.classList.add('d-none');
        successBox.classList.add('d-none');
    }

    function formatBytes(bytes) {
        if (bytes >= 1024 * 1024) {
            return (bytes / (1024 * 1024)).toFixed(2) + ' MB';
        }
        return (bytes / 1024).toFixed(1) + ' KB';
    }

    // ---------------------------------------------------------- coordinates

    // PDF user space (bottom-left origin) -> CSS pixels inside the canvas.
    // Rotation is always a multiple of 90 degrees, so the two converted
    // corners are opposite corners of an axis-aligned display rectangle —
    // but which is "top-left" depends on the rotation, so normalize with
    // min/max (a naive br - tl goes negative under 90/270 degree rotation).
    function elBox(el) {
        var vp = state.cssViewport;
        var a = vp.convertToViewportPoint(el.x, el.y + el.h);
        var b = vp.convertToViewportPoint(el.x + el.w, el.y);
        var left = Math.min(a[0], b[0]);
        var top = Math.min(a[1], b[1]);
        return {
            left: left,
            top: top,
            width: Math.abs(b[0] - a[0]),
            height: Math.abs(b[1] - a[1])
        };
    }

    // Client pixels (relative to the canvas) -> PDF user space.
    function cssToPdf(clientX, clientY) {
        var rect = canvas.getBoundingClientRect();
        return state.cssViewport.convertToPdfPoint(clientX - rect.left, clientY - rect.top);
    }

    // setPointerCapture throws for synthetic pointers (tests, automation);
    // capture is an ergonomic nicety, never load-bearing, so tolerate it.
    function capturePointer(e) {
        try { overlay.setPointerCapture(e.pointerId); } catch (err) { /* ignore */ }
    }

    // Page rotation normalized to 0/90/180/270 (pdf.js exposes it in degrees).
    function pageRotation() {
        return ((state.pdfPage.rotate % 360) + 360) % 360;
    }

    // The corner of the box that stays anchored while resizing: the display
    // top-left corner expressed in user space, which depends on rotation.
    //   0:   user top-left      (x,     y + h)
    //   90:  user bottom-left   (x,     y)
    //   180: user bottom-right  (x + w, y)
    //   270: user top-right     (x + w, y + h)
    function resizeAnchor(el, rot) {
        switch (rot) {
            case 90:  return { x: el.x, y: el.y };
            case 180: return { x: el.x + el.w, y: el.y };
            case 270: return { x: el.x + el.w, y: el.y + el.h };
            default:  return { x: el.x, y: el.y + el.h };
        }
    }

    // Keeps an element's box inside its OWN page's view box (and within the
    // server's 4..4096pt side limits). Page views are cached at load (see
    // cachePageViews); until the cache catches up, the displayed page's view
    // is the fallback, and with neither available the clamp is skipped —
    // the server's ValidatePlacement re-checks placement on submit anyway.
    function clampToPage(el) {
        var v = state.views[el.page] || (el.page === state.page ? state.view : null);
        if (!v) { return; }
        el.w = clamp(el.w, 4, Math.min(4096, v[2] - v[0]));
        el.h = clamp(el.h, 4, Math.min(4096, v[3] - v[1]));
        el.x = clamp(el.x, v[0], v[2] - el.w);
        el.y = clamp(el.y, v[1], v[3] - el.h);
    }

    // ------------------------------------------------------------- snapping

    function snapGrid(value) {
        return Math.round(value / GRID_SIZE) * GRID_SIZE;
    }

    // Align targets on one page: every OTHER element's left/right/center-x
    // and bottom/top/center-y lines, in user space.
    function snapLines(page, exceptId) {
        var v = [];
        var h = [];
        state.elements.forEach(function (o) {
            if (o.page !== page || o.id === exceptId) { return; }
            v.push(o.x, o.x + o.w, o.x + o.w / 2);
            h.push(o.y, o.y + o.h, o.y + o.h / 2);
        });
        return { v: v, h: h };
    }

    // Closest line to a value within the threshold, or null.
    function bestSnap(value, lines, threshold) {
        var best = null;
        for (var i = 0; i < lines.length; i++) {
            var delta = lines[i] - value;
            if (Math.abs(delta) <= threshold &&
                (!best || Math.abs(delta) < Math.abs(best.delta))) {
                best = { delta: delta, line: lines[i] };
            }
        }
        return best;
    }

    // Best snap across several candidate values (box edges + center) on one
    // axis — the rigid box moves by the winner's delta.
    function bestAxisSnap(values, lines, threshold) {
        var best = null;
        for (var i = 0; i < values.length; i++) {
            var s = bestSnap(values[i], lines, threshold);
            if (s && (!best || Math.abs(s.delta) < Math.abs(best.delta))) {
                best = s;
            }
        }
        return best;
    }

    // Aligns a moved/created box {x, y, w, h, page, id} to other elements on
    // its page: each axis takes its closest edge/center match. Returns the
    // wanted guide lines; the caller draws only the ones the box actually
    // lands on after clamping (drawGuides).
    function snapBoxToElements(box, threshold) {
        var lines = snapLines(box.page, box.id);
        var sx = bestAxisSnap([box.x, box.x + box.w / 2, box.x + box.w], lines.v, threshold);
        var sy = bestAxisSnap([box.y, box.y + box.h / 2, box.y + box.h], lines.h, threshold);
        if (sx) { box.x += sx.delta; }
        if (sy) { box.y += sy.delta; }
        return { v: sx ? sx.line : null, h: sy ? sy.line : null };
    }

    // Resizing snaps the edges that FOLLOW THE POINTER (per rotation:
    // 0 right+bottom, 90 right+top, 180 left+top, 270 left+bottom); the
    // anchored corner never moves, so the delta lands on w/h (and x/y for
    // left/bottom edges). Element lines win; with none matched the grid
    // takes over (no guide — the grid itself is the visual).
    function applyResizeSnap(el, rot, threshold) {
        var lines = snapLines(el.page, el.id);
        var movingLeft = rot === 180 || rot === 270;
        var movingBottom = rot === 0 || rot === 270;
        var wanted = { v: null, h: null };

        var vEdge = movingLeft ? el.x : el.x + el.w;
        var vSnap = bestSnap(vEdge, lines.v, threshold);
        var vTarget = vSnap ? vSnap.line : (state.grid ? snapGrid(vEdge) : vEdge);
        var vDelta = vTarget - vEdge;
        if (vDelta !== 0) {
            if (movingLeft) { el.x += vDelta; el.w -= vDelta; }
            else { el.w += vDelta; }
            el.w = clamp(el.w, 4, 4096);
        }
        if (vSnap) { wanted.v = vSnap.line; }

        var hEdge = movingBottom ? el.y : el.y + el.h;
        var hSnap = bestSnap(hEdge, lines.h, threshold);
        var hTarget = hSnap ? hSnap.line : (state.grid ? snapGrid(hEdge) : hEdge);
        var hDelta = hTarget - hEdge;
        if (hDelta !== 0) {
            if (movingBottom) { el.y += hDelta; el.h -= hDelta; }
            else { el.h += hDelta; }
            el.h = clamp(el.h, 4, 4096);
        }
        if (hSnap) { wanted.h = hSnap.line; }

        return wanted;
    }

    // --- guides + grid overlay ---------------------------------------------

    function clearGuides() {
        pageWrap.querySelectorAll('.snap-guide').forEach(function (g) { g.remove(); });
    }

    function addGuide(axis, value) {
        var vp = state.cssViewport;
        var v = state.view;
        if (!vp || !v) { return; }
        var a, b;
        if (axis === 'v') {
            a = vp.convertToViewportPoint(value, v[1]);
            b = vp.convertToViewportPoint(value, v[3]);
        } else {
            a = vp.convertToViewportPoint(v[0], value);
            b = vp.convertToViewportPoint(v[2], value);
        }
        // Under /Rotate 90/270 a user-space line maps onto the DISPLAY's
        // other axis, so the guide's orientation follows the converted
        // points, not the user axis (a hardcoded class would collapse the
        // guide to a 0-length sliver at those rotations).
        var vertical = Math.abs(b[0] - a[0]) < Math.abs(b[1] - a[1]);
        var g = document.createElement('div');
        g.className = 'snap-guide ' + (vertical ? 'v' : 'h');
        if (vertical) {
            g.style.left = Math.min(a[0], b[0]) + 'px';
            g.style.top = '0px';
            g.style.height = Math.abs(b[1] - a[1]) + 'px';
        } else {
            g.style.top = Math.min(a[1], b[1]) + 'px';
            g.style.left = '0px';
            g.style.width = Math.abs(b[0] - a[0]) + 'px';
        }
        pageWrap.appendChild(g);
    }

    // Guides are drawn only for lines the box truly lands on: clampToPage
    // after a snap can push an edge off its line, and a guide would lie.
    function drawGuides(box, wanted) {
        clearGuides();
        if (!wanted) { return; }
        var eps = 0.011;
        function honored(axis, values) {
            var line = wanted[axis];
            if (line == null) { return; }
            if (values.some(function (v2) { return Math.abs(v2 - line) < eps; })) {
                addGuide(axis, line);
            }
        }
        honored('v', [box.x, box.x + box.w, box.x + box.w / 2]);
        honored('h', [box.y, box.y + box.h, box.y + box.h / 2]);
    }

    // Paints the grid overlay: lines at user-space multiples of GRID_SIZE.
    // Under any 90-degree rotation the two user axes map onto the display
    // x/y axes (possibly swapped), but the pattern period is GRID_SIZE *
    // scale in BOTH directions and the display position of user (0, 0) is
    // the phase of both line families — one formula covers all rotations.
    function renderGrid() {
        if (!state.grid || !state.cssViewport) {
            gridLayer.classList.remove('on');
            return;
        }
        var period = GRID_SIZE * state.scale;
        var o = state.cssViewport.convertToViewportPoint(0, 0);
        var px = ((o[0] % period) + period) % period;
        var py = ((o[1] % period) + period) % period;
        var line = 'rgba(62, 110, 100, 0.20)';
        gridLayer.style.backgroundImage =
            'repeating-linear-gradient(to right, ' + line + ' 0 1px, transparent 1px ' + period + 'px),' +
            'repeating-linear-gradient(to bottom, ' + line + ' 0 1px, transparent 1px ' + period + 'px)';
        gridLayer.style.backgroundPosition = px + 'px ' + py + 'px, ' + px + 'px ' + py + 'px';
        gridLayer.classList.add('on');
    }

    // Caches every page's view box so clamping works for elements whose page
    // is not the one being rendered (the page-move selector, cross-page X/Y
    // edits). pdf.js getPage is lazy — it parses the page dictionary only,
    // no rendering — so this stays cheap even for long documents. Failures
    // (or a document replaced mid-flight) just leave pages uncached; the
    // clampToPage fallback covers those.
    function cachePageViews(pdf) {
        var jobs = [];
        for (var p = 1; p <= pdf.numPages; p++) {
            jobs.push(pdf.getPage(p).then(function (pg) {
                if (state.pdf === pdf) { state.views[pg.pageNumber] = pg.view; }
            }).catch(function () { /* leave uncached */ }));
        }
        return Promise.all(jobs);
    }

    // Page text has no intrinsic size: derive the client-side handle box
    // from its content so selection/dragging works and the server's
    // placement check has something to contain. Line height matches the
    // server's leading (1.2 x font size).
    function estimatePageText(el) {
        var lines = (el.text || '').split('\n');
        var longest = 1;
        for (var i = 0; i < lines.length; i++) {
            longest = Math.max(longest, lines[i].length);
        }
        el.w = clamp(longest * el.fontSize * 0.55, 4, 4096);
        el.h = clamp(lines.length * el.fontSize * 1.2 + el.fontSize * 0.5, 4, 4096);
    }

    // ------------------------------------------------------------- elements

    // Set (not a plain object) so inherited keys like "toString" can never
    // read as taken.
    function suggestName(prefix) {
        var taken = new Set();
        state.elements.forEach(function (el) {
            if (el.name) { taken.add(el.name); }
            if (el.group) { taken.add(el.group); }
        });
        var i = 1;
        while (taken.has(prefix + i)) { i++; }
        return prefix + i;
    }

    // Radio groups: reuse the group of the most recently added radio so
    // consecutive radio placements build one option list; the option name
    // is the next free "Option N" inside that group.
    function suggestRadio() {
        var group = null;
        for (var i = state.elements.length - 1; i >= 0; i--) {
            if (state.elements[i].kind === 'radio' && state.elements[i].group) {
                group = state.elements[i].group;
                break;
            }
        }
        if (!group) {
            group = suggestName('group');
        }
        var used = new Set();
        state.elements.forEach(function (el) {
            if (el.kind === 'radio' && el.group === group) { used.add(el.state); }
        });
        var n = 1;
        while (used.has('Option ' + n)) { n++; }
        return { group: group, state: 'Option ' + n };
    }

    function createElement(kind, page, x, y, w, h) {
        var el = {
            id: state.nextId++,
            kind: kind,
            page: page,
            x: round2(x),
            y: round2(y),
            w: round2(w),
            h: round2(h),
            fontSize: 10,
            color: '#1a1a1a',
        };
        switch (kind) {
            case 'text-field':
                el.name = suggestName('field');
                el.value = '';
                el.readOnly = false;
                el.placeholder = false;
                break;
            case 'checkbox':
                el.name = suggestName('checkbox');
                el.checked = false;
                break;
            case 'radio':
                var radio = suggestRadio();
                el.group = radio.group;
                el.state = radio.state;
                el.checked = false;
                break;
            case 'dropdown':
                el.name = suggestName('dropdown');
                el.options = ['Option 1', 'Option 2'];
                el.selected = 'Option 1';
                break;
            case 'note':
                el.text = '';
                break;
            case 'page-text':
                el.fontSize = 12;
                el.text = '';
                estimatePageText(el);
                break;
        }
        clampToPage(el);
        return el;
    }

    // Wire shape for the server (PdfFormElementDto): only the properties
    // relevant to the kind, geometry rounded to 2 decimals.
    function toDto(el) {
        var dto = {
            kind: el.kind,
            page: el.page,
            x: round2(el.x),
            y: round2(el.y),
            w: round2(el.w),
            h: round2(el.h),
            fontSize: round2(el.fontSize),
            color: el.color,
        };
        switch (el.kind) {
            case 'text-field':
                dto.name = el.name;
                dto.value = el.value;
                dto.readOnly = el.readOnly;
                dto.placeholder = el.placeholder;
                break;
            case 'checkbox':
                dto.name = el.name;
                dto.checked = el.checked;
                break;
            case 'radio':
                dto.group = el.group;
                dto.state = el.state;
                dto.checked = el.checked;
                break;
            case 'dropdown':
                dto.name = el.name;
                dto.options = el.options;
                dto.selected = el.selected;
                break;
            case 'note':
                dto.text = el.text;
                break;
            case 'page-text':
                dto.text = el.text;
                break;
        }
        return dto;
    }

    function select(id) {
        state.selectedId = id;
        renderOverlay();
        renderProps();
    }

    function deleteSelected() {
        if (state.selectedId == null) { return; }
        state.elements = state.elements.filter(function (el) { return el.id !== state.selectedId; });
        state.selectedId = null;
        renderOverlay();
        renderProps();
    }

    // One radio kid holds the group's value at a time.
    function setRadioChecked(el, checked) {
        el.checked = checked;
        if (checked) {
            state.elements.forEach(function (other) {
                if (other !== el && other.kind === 'radio' && other.group === el.group) {
                    other.checked = false;
                }
            });
        }
    }

    // ------------------------------------------------------------- rendering

    // The in-flight pdf.js RenderTask, kept so a superseding render can
    // cancel it: two renders racing on the same canvas interleave into
    // corrupted pixels, and pdf.js only guards against that itself when the
    // canvas is passed in the render params (we pass a context).
    var renderTask = null;

    async function renderPage() {
        var token = ++state.renderToken;
        var pdfPage;
        try {
            pdfPage = await state.pdf.getPage(state.page);
        } catch (err) {
            // Same rule as the render-task catch below: a SUPERSEDED render
            // must not report failure. A stale getPage rejection (fast
            // page-nav / zoom spam, or a page from a rolled-back document)
            // reaching renderFailed would null the proxies of the CURRENT,
            // perfectly fine render and inert the editor.
            if (token !== state.renderToken) { return; }
            throw err;
        }
        // Check BEFORE committing state: a slower stale getPage resolving
        // after a newer render completed must not repoint state.pdfPage at
        // the old document/page — pageRotation() would then anchor resize
        // and snap edges to the wrong user-space corner on 90/270° pages.
        if (token !== state.renderToken) { return; }
        state.pdfPage = pdfPage;

        // Supersede any in-flight render before touching the canvas: the
        // canvas.width assignment below clears it mid-paint otherwise.
        if (renderTask) { renderTask.cancel(); }
        renderTask = null;

        state.view = pdfPage.view;
        state.views[state.page] = state.view;
        var dpr = window.devicePixelRatio || 1;
        state.cssViewport = pdfPage.getViewport({ scale: state.scale });
        var renderViewport = pdfPage.getViewport({ scale: state.scale * dpr });

        canvas.width = Math.floor(renderViewport.width);
        canvas.height = Math.floor(renderViewport.height);
        canvas.style.width = state.cssViewport.width + 'px';
        canvas.style.height = state.cssViewport.height + 'px';
        pageWrap.style.width = canvas.style.width;
        pageWrap.style.height = canvas.style.height;

        renderTask = pdfPage.render(
            { canvasContext: canvas.getContext('2d'), viewport: renderViewport });
        try {
            await renderTask.promise;
        } catch (err) {
            // A cancelled render rejects with RenderingCancelledException;
            // that (and any other stale render) exits quietly here — the
            // superseding renderPage owns the canvas now.
            if (token !== state.renderToken) { return; }
            throw err;
        }
        renderTask = null;
        if (token !== state.renderToken) { return; }

        pageInfo.textContent = state.page + ' / ' + state.pageCount;
        document.getElementById('pagePrev').disabled = state.page <= 1;
        document.getElementById('pageNext').disabled = state.page >= state.pageCount;
        zoomLabel.textContent = Math.round(state.scale * 100) + '%';
        clearGuides();
        renderGrid();
        renderOverlay();
    }

    function buildElDiv(el) {
        var div = document.createElement('div');
        div.className = 'pdf-el el-' + el.kind +
            (el.id === state.selectedId ? ' selected' : '');
        div.dataset.id = String(el.id);
        var box = elBox(el);
        div.style.left = box.left + 'px';
        div.style.top = box.top + 'px';
        div.style.width = box.width + 'px';
        div.style.height = box.height + 'px';

        var s = state.scale;
        switch (el.kind) {
            case 'text-field':
            case 'dropdown': {
                var span = document.createElement('span');
                span.className = 'el-text';
                var text = el.kind === 'text-field' ? (el.value || '') : (el.selected || '');
                span.textContent = text;
                span.style.fontSize = el.fontSize * s + 'px';
                // Placeholder text is a gray hint, not a value (the server
                // writes it that way); mirror it in the overlay.
                span.style.color = (el.kind === 'text-field' && el.placeholder && text)
                    ? '#8c8c8c' : el.color;
                div.appendChild(span);
                if (el.kind === 'dropdown') {
                    var arrow = document.createElement('span');
                    arrow.className = 'dd-arrow';
                    div.appendChild(arrow);
                }
                div.title = (KIND_LABELS[el.kind] + ': ' + el.name);
                break;
            }
            case 'checkbox':
                if (el.checked) { div.innerHTML = CHECK_SVG; }
                div.title = 'Checkbox: ' + el.name;
                break;
            case 'radio':
                if (el.checked) {
                    var dot = document.createElement('span');
                    dot.className = 'radio-dot';
                    div.appendChild(dot);
                }
                div.title = 'Radio: ' + el.group + ' / ' + el.state;
                break;
            case 'note': {
                // Show the note text in the overlay (a real PDF only reveals
                // it when the annotation is opened — the server writes /Open
                // true so viewers show it too).
                var noteText = document.createElement('span');
                noteText.className = 'note-text';
                noteText.textContent = el.text || '';
                div.appendChild(noteText);
                div.title = el.text || 'Sticky note';
                break;
            }
            case 'page-text': {
                var pt = document.createElement('span');
                pt.className = 'el-text pt-text';
                pt.textContent = el.text || '';
                pt.style.fontSize = el.fontSize * s + 'px';
                pt.style.lineHeight = el.fontSize * 1.2 * s + 'px';
                pt.style.color = el.color;
                div.appendChild(pt);
                div.title = 'Page text';
                break;
            }
        }

        if (RESIZABLE[el.kind]) {
            var handle = document.createElement('span');
            handle.className = 'resize-handle';
            div.appendChild(handle);
        }
        return div;
    }

    function renderOverlay() {
        // No page is currently painted (a failed render drops the viewport
        // proxies — see renderFailed): there is no display space to place
        // boxes in, so the overlay stays empty instead of elBox throwing on
        // a null viewport. The next successful render repaints the boxes.
        if (!state.cssViewport) {
            overlay.textContent = '';
            return;
        }
        overlay.textContent = '';
        state.elements.forEach(function (el) {
            if (el.page === state.page) {
                overlay.appendChild(buildElDiv(el));
            }
        });
    }

    // -------------------------------------------------------- property panel

    function propRow(labelText, control) {
        var wrap = document.createElement('div');
        wrap.className = 'mb-2';
        var label = document.createElement('label');
        label.className = 'form-label mb-0 small text-muted';
        label.textContent = labelText;
        wrap.appendChild(label);
        wrap.appendChild(control);
        return wrap;
    }

    function textInput(value, onInput) {
        var input = document.createElement('input');
        input.type = 'text';
        input.className = 'form-control form-control-sm';
        input.value = value == null ? '' : value;
        input.addEventListener('input', function () { onInput(input.value); });
        return input;
    }

    function areaInput(value, onInput, rows) {
        var input = document.createElement('textarea');
        input.className = 'form-control form-control-sm';
        input.rows = rows || 3;
        input.value = value == null ? '' : value;
        input.addEventListener('input', function () { onInput(input.value); });
        return input;
    }

    function numInput(value, min, max, onInput, step) {
        var input = document.createElement('input');
        input.type = 'number';
        input.className = 'form-control form-control-sm';
        input.min = String(min);
        input.max = String(max);
        input.step = String(step || 1);
        input.value = String(round2(value));
        input.addEventListener('input', function () {
            var v = parseFloat(input.value);
            // Clamp the STATE on every keystroke so the element never holds
            // an out-of-range value, but leave the box alone: rewriting
            // mid-typing corrupts in-progress values (typing "30" into a
            // min-4 font-size field would clamp the lone "3" to "4" first).
            if (isFinite(v)) { onInput(clamp(v, min, max)); }
        });
        input.addEventListener('change', function () {
            // Commit-time sync: snap the box to the clamped value. change
            // fires on blur, so clicking the download button (which blurs
            // the field) still leaves box and state honest.
            var v = parseFloat(input.value);
            if (!isFinite(v)) { return; }
            var c = clamp(v, min, max);
            input.value = String(round2(c));
            onInput(c);
        });
        return input;
    }

    function checkInput(checked, onChange) {
        var input = document.createElement('input');
        input.type = 'checkbox';
        input.className = 'form-check-input';
        input.checked = !!checked;
        input.addEventListener('change', function () { onChange(input.checked); });
        return input;
    }

    function colorInput(value, onChange) {
        var input = document.createElement('input');
        input.type = 'color';
        input.className = 'form-control form-control-sm color-input';
        input.value = /^#[0-9a-fA-F]{6}$/.test(value || '') ? value : '#1a1a1a';
        input.addEventListener('input', function () { onChange(input.value); });
        return input;
    }

    function xywHRows(el, withSize) {
        var frag = document.createDocumentFragment();
        // Bound the X/Y inputs by the element's own page's view box when
        // cached (falls back to the displayed page's view; with neither —
        // e.g. right after a failed render dropped the proxies — fall back
        // to the server's placement limits, which re-check on submit).
        var v = state.views[el.page] || state.view || [0, 0, 4096, 4096];
        var row = document.createElement('div');
        row.className = 'row g-1 mb-2';
        function cell(labelText, control) {
            var col = document.createElement('div');
            col.className = 'col';
            var label = document.createElement('label');
            label.className = 'form-label mb-0 small text-muted';
            label.textContent = labelText;
            col.appendChild(label);
            col.appendChild(control);
            row.appendChild(col);
        }
        cell('X', numInput(el.x, v[0], v[2], function (v2) {
            el.x = v2; clampToPage(el); renderOverlay();
        }, 0.5));
        cell('Y', numInput(el.y, v[1], v[3], function (v2) {
            el.y = v2; clampToPage(el); renderOverlay();
        }, 0.5));
        if (withSize) {
            cell('W', numInput(el.w, 4, 4096, function (v2) {
                el.w = v2; clampToPage(el); renderOverlay();
            }, 0.5));
            cell('H', numInput(el.h, 4, 4096, function (v2) {
                el.h = v2; clampToPage(el); renderOverlay();
            }, 0.5));
        }
        frag.appendChild(row);
        return frag;
    }

    function renderProps() {
        propsBody.textContent = '';
        var el = state.selectedId != null ? elementById(state.selectedId) : null;
        if (!el) {
            propsTitle.textContent = 'Properties';
            var hint = document.createElement('p');
            hint.className = 'text-muted small mb-0';
            hint.textContent = 'Pick a tool and drag on the page to add an element, or ' +
                'click an existing element to edit it here. Delete removes the selected ' +
                'element. Radio options sharing a group name belong to one group.';
            propsBody.appendChild(hint);
            return;
        }

        propsTitle.textContent = KIND_LABELS[el.kind] + ' (page ' + el.page + ')';
        var frag = document.createDocumentFragment();

        // Page selector: move the element to another page.
        var pageSelect = document.createElement('select');
        pageSelect.className = 'form-select form-select-sm';
        for (var p = 1; p <= state.pageCount; p++) {
            var opt = document.createElement('option');
            opt.value = String(p);
            opt.textContent = 'Page ' + p;
            if (p === el.page) { opt.selected = true; }
            pageSelect.appendChild(opt);
        }
        pageSelect.addEventListener('change', function () {
            el.page = parseInt(pageSelect.value, 10);
            clampToPage(el);
            renderOverlay();
            // Rebuild the panel: the title's page label and the X/Y input
            // bounds below are per-page and would otherwise go stale.
            renderProps();
        });
        frag.appendChild(propRow('Page', pageSelect));

        switch (el.kind) {
            case 'text-field':
                frag.appendChild(propRow('Field name', textInput(el.name, function (v) {
                    el.name = v;
                })));
                frag.appendChild(propRow('Value', textInput(el.value, function (v) {
                    el.value = v; renderOverlay();
                })));
                var phWrap = document.createElement('div');
                phWrap.className = 'form-check mb-2';
                var phInput = checkInput(el.placeholder, function (v) {
                    el.placeholder = v; renderOverlay();
                });
                phInput.id = 'propPlaceholder';
                var phLabel = document.createElement('label');
                phLabel.className = 'form-check-label small';
                phLabel.htmlFor = 'propPlaceholder';
                phLabel.textContent = 'Placeholder (gray hint text)';
                phWrap.appendChild(phInput);
                phWrap.appendChild(phLabel);
                frag.appendChild(phWrap);
                frag.appendChild(propRow('Font size (4-72)', numInput(el.fontSize, 4, 72, function (v) {
                    el.fontSize = v; renderOverlay();
                }, 0.5)));
                frag.appendChild(propRow('Color', colorInput(el.color, function (v) {
                    el.color = v; renderOverlay();
                })));
                var roWrap = document.createElement('div');
                roWrap.className = 'form-check mb-2';
                var roInput = checkInput(el.readOnly, function (v) { el.readOnly = v; });
                roInput.id = 'propReadOnly';
                var roLabel = document.createElement('label');
                roLabel.className = 'form-check-label small';
                roLabel.htmlFor = 'propReadOnly';
                roLabel.textContent = 'Read-only';
                roWrap.appendChild(roInput);
                roWrap.appendChild(roLabel);
                frag.appendChild(roWrap);
                frag.appendChild(xywHRows(el, true));
                break;

            case 'checkbox':
                frag.appendChild(propRow('Field name', textInput(el.name, function (v) {
                    el.name = v;
                })));
                var cbWrap = document.createElement('div');
                cbWrap.className = 'form-check mb-2';
                var cbInput = checkInput(el.checked, function (v) {
                    el.checked = v; renderOverlay();
                });
                cbInput.id = 'propChecked';
                var cbLabel = document.createElement('label');
                cbLabel.className = 'form-check-label small';
                cbLabel.htmlFor = 'propChecked';
                cbLabel.textContent = 'Checked';
                cbWrap.appendChild(cbInput);
                cbWrap.appendChild(cbLabel);
                frag.appendChild(cbWrap);
                frag.appendChild(xywHRows(el, true));
                break;

            case 'radio':
                frag.appendChild(propRow('Group name', textInput(el.group, function (v) {
                    el.group = v;
                })));
                frag.appendChild(propRow('Option name', textInput(el.state, function (v) {
                    el.state = v; renderOverlay();
                })));
                var rbWrap = document.createElement('div');
                rbWrap.className = 'form-check mb-2';
                var rbInput = checkInput(el.checked, function (v) {
                    setRadioChecked(el, v); renderOverlay();
                });
                rbInput.id = 'propSelected';
                var rbLabel = document.createElement('label');
                rbLabel.className = 'form-check-label small';
                rbLabel.htmlFor = 'propSelected';
                rbLabel.textContent = 'Selected by default';
                rbWrap.appendChild(rbInput);
                rbWrap.appendChild(rbLabel);
                frag.appendChild(rbWrap);
                frag.appendChild(xywHRows(el, true));
                break;

            case 'dropdown': {
                frag.appendChild(propRow('Field name', textInput(el.name, function (v) {
                    el.name = v;
                })));
                var selSelect = document.createElement('select');
                selSelect.className = 'form-select form-select-sm';
                function refreshDropdownSelect() {
                    selSelect.textContent = '';
                    (el.options || []).forEach(function (option) {
                        var opt = document.createElement('option');
                        opt.value = option;
                        opt.textContent = option;
                        if (option === el.selected) { opt.selected = true; }
                        selSelect.appendChild(opt);
                    });
                }
                refreshDropdownSelect();
                var optionsArea = areaInput((el.options || []).join('\n'), function (v) {
                    var options = v.split('\n').map(function (o) { return o.trim(); })
                        .filter(function (o) { return o.length > 0; });
                    el.options = options.length ? options : [''];
                    if (el.options.indexOf(el.selected) === -1) {
                        el.selected = el.options[0];
                        // Rebuild ONLY the <select>: this handler fires on
                        // every keystroke, and a full renderProps() would
                        // destroy the textarea mid-typing (deleting the line
                        // that holds the selected option is an ordinary edit).
                        refreshDropdownSelect();
                    }
                    renderOverlay();
                }, 3);
                frag.appendChild(propRow('Options (one per line)', optionsArea));
                selSelect.addEventListener('change', function () {
                    el.selected = selSelect.value; renderOverlay();
                });
                frag.appendChild(propRow('Selected', selSelect));
                frag.appendChild(propRow('Font size (4-72)', numInput(el.fontSize, 4, 72, function (v) {
                    el.fontSize = v; renderOverlay();
                }, 0.5)));
                frag.appendChild(propRow('Color', colorInput(el.color, function (v) {
                    el.color = v; renderOverlay();
                })));
                frag.appendChild(xywHRows(el, true));
                break;
            }

            case 'note':
                frag.appendChild(propRow('Note text', areaInput(el.text, function (v) {
                    el.text = v; renderOverlay();
                }, 4)));
                frag.appendChild(xywHRows(el, true));
                break;

            case 'page-text':
                frag.appendChild(propRow('Text', areaInput(el.text, function (v) {
                    el.text = v; estimatePageText(el); clampToPage(el); renderOverlay();
                }, 4)));
                frag.appendChild(propRow('Font size (4-72)', numInput(el.fontSize, 4, 72, function (v) {
                    el.fontSize = v; estimatePageText(el); clampToPage(el); renderOverlay();
                }, 0.5)));
                frag.appendChild(propRow('Color', colorInput(el.color, function (v) {
                    el.color = v; renderOverlay();
                })));
                frag.appendChild(xywHRows(el, false));
                break;
        }

        var deleteWrap = document.createElement('div');
        deleteWrap.className = 'd-grid mt-3';
        var deleteBtn = document.createElement('button');
        deleteBtn.type = 'button';
        deleteBtn.className = 'btn btn-sm btn-outline-danger';
        deleteBtn.textContent = 'Delete element';
        deleteBtn.addEventListener('click', deleteSelected);
        deleteWrap.appendChild(deleteBtn);
        frag.appendChild(deleteWrap);

        propsBody.appendChild(frag);
    }

    // ------------------------------------------------------------ interaction

    function setTool(tool) {
        state.tool = tool;
        document.querySelectorAll('.tool-btn').forEach(function (btn) {
            btn.classList.toggle('active', btn.dataset.tool === tool);
        });
        overlay.classList.toggle('creating', tool !== 'select');
    }

    document.querySelectorAll('.tool-btn').forEach(function (btn) {
        btn.addEventListener('click', function () { setTool(btn.dataset.tool); });
    });

    function positionBand(band, x, y, w, h) {
        var vp = state.cssViewport;
        var a = vp.convertToViewportPoint(x, y + h);
        var b = vp.convertToViewportPoint(x + w, y);
        var left = Math.min(a[0], b[0]);
        var top = Math.min(a[1], b[1]);
        band.style.left = left + 'px';
        band.style.top = top + 'px';
        band.style.width = Math.abs(b[0] - a[0]) + 'px';
        band.style.height = Math.abs(b[1] - a[1]) + 'px';
    }

    overlay.addEventListener('pointerdown', function (e) {
        if (e.button !== 0 || !state.pdf) { return; }
        // Ignore pointer work until the canvas is actually showing a page:
        // a load in flight (or rolled back after a failure) can leave the
        // viewport/page proxies null or stale, and cssToPdf/pageRotation
        // would throw on them.
        if (!state.cssViewport || !state.pdfPage) { return; }
        e.preventDefault();

        var elDiv = e.target.closest('.pdf-el');
        if (state.tool === 'select') {
            if (!elDiv) {
                select(null);
                return;
            }
            var el = elementById(parseInt(elDiv.dataset.id, 10));
            if (!el) { return; }
            if (el.id !== state.selectedId) {
                select(el.id);
            }
            var start = cssToPdf(e.clientX, e.clientY);
            if (e.target.closest('.resize-handle')) {
                // The handle is the box's bottom-right corner in *display*
                // space; the opposite corner (display top-left) stays
                // anchored. Which user-space corner that is depends on the
                // page rotation, so capture it once at pointerdown.
                var rot = pageRotation();
                drag = {
                    mode: 'resize', el: el,
                    rot: rot,
                    anchor: resizeAnchor(el, rot),
                };
            } else {
                drag = { mode: 'move', el: el, startX: start[0], startY: start[1], x0: el.x, y0: el.y };
            }
            capturePointer(e);
            return;
        }

        // A creation tool: drag a rubber-band box (or click for the default).
        var pt = cssToPdf(e.clientX, e.clientY);
        var band = document.createElement('div');
        band.className = 'pdf-el create-band';
        overlay.appendChild(band);
        drag = { mode: 'create', kind: state.tool, startX: pt[0], startY: pt[1], band: band, moved: false };
        capturePointer(e);
    });

    overlay.addEventListener('pointermove', function (e) {
        if (!drag) { return; }
        // A render can fail mid-drag and drop the viewport proxies
        // (renderFailed): stop tracking instead of throwing on the null
        // viewport. pointerup still finalizes and clears the drag.
        if (!state.cssViewport || !state.view) { return; }
        var pt = cssToPdf(e.clientX, e.clientY);
        var v = state.view;
        // Ctrl (or Cmd) held during a drag bypasses grid + element snapping.
        var bypass = e.ctrlKey || e.metaKey;
        var threshold = SNAP_PX / state.scale;

        if (drag.mode === 'create') {
            var rawW = Math.abs(pt[0] - drag.startX);
            var rawH = Math.abs(pt[1] - drag.startY);
            var ax = drag.startX, ay = drag.startY, ex = pt[0], ey = pt[1];
            if (state.grid && !bypass) {
                ax = snapGrid(ax); ay = snapGrid(ay);
                ex = snapGrid(ex); ey = snapGrid(ey);
            }
            var x = clamp(Math.min(ax, ex), v[0], v[2]);
            var y = clamp(Math.min(ay, ey), v[1], v[3]);
            var w = Math.min(Math.abs(ex - ax), v[2] - x);
            var h = Math.min(Math.abs(ey - ay), v[3] - y);
            if (rawW > 2 || rawH > 2) { drag.moved = true; }
            drag.box = { page: state.page, id: -1, x: x, y: y, w: w, h: h };
            var createGuides = null;
            if (!bypass) {
                createGuides = snapBoxToElements(drag.box, threshold);
                clampToPage(drag.box);
            }
            positionBand(drag.band, drag.box.x, drag.box.y,
                Math.max(drag.box.w, 1), Math.max(drag.box.h, 1));
            drawGuides(drag.box, createGuides);
        } else if (drag.mode === 'move') {
            drag.el.x = drag.x0 + (pt[0] - drag.startX);
            drag.el.y = drag.y0 + (pt[1] - drag.startY);
            if (state.grid && !bypass) {
                drag.el.x = snapGrid(drag.el.x);
                drag.el.y = snapGrid(drag.el.y);
            }
            clampToPage(drag.el);
            // Element snap/align runs last so it wins over the grid; the
            // clamp after it keeps the box on the page (a snapped edge that
            // the clamp pushed off its line simply loses its guide).
            var moveGuides = null;
            if (!bypass) {
                moveGuides = snapBoxToElements(drag.el, threshold);
                clampToPage(drag.el);
            }
            renderOverlay();
            drawGuides(drag.el, moveGuides);
        } else if (drag.mode === 'resize') {
            // The anchored corner stays put; which user-space edges move
            // depends on the page rotation (see resizeAnchor).
            var el = drag.el;
            var w, h;
            switch (drag.rot) {
                case 90:  // anchored: left + bottom edges
                    w = clamp(pt[0] - el.x, 4, 4096);
                    h = clamp(pt[1] - el.y, 4, 4096);
                    break;
                case 180: // anchored: right + bottom edges
                    w = clamp(drag.anchor.x - pt[0], 4, 4096);
                    el.x = drag.anchor.x - w;
                    h = clamp(pt[1] - el.y, 4, 4096);
                    break;
                case 270: // anchored: right + top edges
                    w = clamp(drag.anchor.x - pt[0], 4, 4096);
                    el.x = drag.anchor.x - w;
                    h = clamp(drag.anchor.y - pt[1], 4, 4096);
                    el.y = drag.anchor.y - h;
                    break;
                default:  // 0: anchored: left + top edges
                    w = clamp(pt[0] - drag.anchor.x, 4, 4096);
                    h = clamp(drag.anchor.y - pt[1], 4, 4096);
                    // The display top edge (user y + h) stays at the anchor,
                    // so the user-space bottom edge follows the pointer.
                    el.y = drag.anchor.y - h;
                    break;
            }
            el.w = w;
            el.h = h;
            var resizeGuides = null;
            if (!bypass) {
                resizeGuides = applyResizeSnap(el, drag.rot, threshold);
            }
            clampToPage(el);
            renderOverlay();
            drawGuides(el, resizeGuides);
        }
    });

    overlay.addEventListener('pointerup', function (e) {
        if (!drag) { return; }
        clearGuides();
        if (drag.mode === 'create') {
            drag.band.remove();
            var kind = drag.kind;
            var defs = KIND_DEFAULTS[kind];
            var x, y, w, h;
            if (drag.moved && drag.box && drag.box.w >= 4 && drag.box.h >= 4 &&
                RESIZABLE[kind]) {
                x = drag.box.x; y = drag.box.y; w = drag.box.w; h = drag.box.h;
            } else {
                // Click (or a too-small drag, or a fixed-size kind): default
                // box with its bottom-left at the click point (grid-snapped
                // unless Ctrl/Cmd was held). Element snapping applies to
                // drag-created boxes only — a default-size click box keeps
                // its click point rather than jumping to a neighbour's edge.
                x = drag.startX; y = drag.startY; w = defs.w; h = defs.h;
                if (state.grid && !e.ctrlKey && !e.metaKey) {
                    x = snapGrid(x);
                    y = snapGrid(y);
                }
            }
            var el = createElement(kind, state.page, x, y, w, h);
            state.elements.push(el);
            setTool('select');
            select(el.id);
            hideMessages();
        } else if (drag.mode === 'move' || drag.mode === 'resize') {
            // The X/Y/W/H inputs went stale during the drag; refresh them.
            renderProps();
        }
        drag = null;
    });

    overlay.addEventListener('pointercancel', function () {
        if (drag) {
            if (drag.mode === 'create') { drag.band.remove(); }
            else { renderProps(); } // move/resize left the X/Y/W/H inputs stale
        }
        clearGuides();
        drag = null;
    });

    document.addEventListener('keydown', function (e) {
        var tag = (document.activeElement && document.activeElement.tagName) || '';
        if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') { return; }
        if (e.key === 'Delete' || e.key === 'Backspace') {
            if (state.selectedId != null) {
                e.preventDefault();
                deleteSelected();
            }
        } else if (e.key === 'Escape') {
            select(null);
        }
    });

    // ------------------------------------------------------------ pdf loading

    // Snapshot of everything loadFile mutates, so a failed load can roll
    // back instead of clobbering an open document or leaving state pointing
    // at a PDF that never rendered.
    function snapshotEditorState() {
        return {
            file: state.file,
            pdf: state.pdf,
            pageCount: state.pageCount,
            page: state.page,
            scale: state.scale,
            elements: state.elements,
            selectedId: state.selectedId,
            views: state.views,
            editorVisible: !editorPanel.classList.contains('d-none'),
        };
    }

    async function loadFile(file) {
        hideMessages();
        var prev = snapshotEditorState();
        try {
            var buf = await file.arrayBuffer();
            var pdf = await pdfjsLib.getDocument(
                Object.assign({ data: buf }, PDFJS_OPTIONS)).promise;
            state.file = file;
            state.pdf = pdf;
            state.pageCount = pdf.numPages;
            state.page = 1;
            state.scale = 1;
            state.elements = [];
            state.selectedId = null;
            state.views = {};
            // Drop the previous document's viewport/page proxies NOW: they
            // stay stale until renderPage repaints, and in that window the
            // pointer guard (which only checks for null) would happily run
            // a creation drag through the OLD document's viewport into the
            // NEW document's empty element list.
            state.pdfPage = null;
            state.view = null;
            state.cssViewport = null;
            // Repaint the chrome NOW too: renderOverlay/renderProps are
            // null-safe, and without this the OLD document's element boxes
            // and props panel linger over the stale canvas for the whole
            // (possibly slow) load.
            renderOverlay();
            renderProps();
            cachePageViews(pdf); // fire-and-forget; clampToPage falls back meanwhile
            await renderPage();
            // Reveal the editor ONLY after the first page rendered: a render
            // failure must not leave a half-open editor with an "Editing …"
            // hint and a Download path for a document that never painted.
            // The upload panel's job is done once the page renders — hide it
            // (only AFTER success, so a render error leaves the upload UI in
            // place). The toolbar Upload button re-opens the picker directly.
            editorPanel.classList.remove('d-none');
            uploadHint.textContent = 'Editing "' + file.name + '" (' +
                formatBytes(file.size) + ', ' + pdf.numPages +
                ' page' + (pdf.numPages === 1 ? '' : 's') + ').';
            uploadHint.classList.remove('d-none');
            uploadPanel.classList.add('d-none');
            renderProps();
            setTool('select');
        } catch (err) {
            // Roll back to the previous editor state: a failed load must not
            // clobber an already-open document, and the stale viewport/page
            // proxies are dropped so pointer handlers stay inert until a
            // successful render repopulates them.
            state.file = prev.file;
            state.pdf = prev.pdf;
            state.pageCount = prev.pageCount;
            state.page = prev.page;
            state.scale = prev.scale;
            state.elements = prev.elements;
            state.selectedId = prev.selectedId;
            state.views = prev.views;
            state.cssViewport = null;
            state.pdfPage = null;
            state.view = null;
            if (prev.editorVisible && prev.pdf) {
                renderPage().catch(renderFailed);
                renderProps();
            }
            showError('That file could not be opened as a PDF' +
                (err && err.message ? ': ' + err.message : '.'));
        }
    }

    fileInput.addEventListener('change', function () {
        var file = fileInput.files[0];
        if (!file) { return; }
        // Clear immediately: an <input type="file"> whose value is unchanged
        // fires no change event, so re-picking the SAME file (retry after a
        // failed load, or replace the open document) would silently do
        // nothing. The File object stays valid after the reset. NB: this
        // leaves the input empty at submit time, so the download POST must
        // send state.file explicitly (see the submit handler) — FormData(form)
        // omits an empty file input.
        fileInput.value = '';
        if (data.maxBytes && file.size > data.maxBytes) {
            showError('"' + file.name + '" is ' + formatBytes(file.size) +
                ', over the limit of ' + formatBytes(data.maxBytes) + '.');
            return;
        }
        loadFile(file);
    });

    // ------------------------------------------------------------- toolbar

    gridToggle.addEventListener('click', function () {
        state.grid = !state.grid;
        gridToggle.classList.toggle('active', state.grid);
        gridToggle.setAttribute('aria-pressed', String(state.grid));
        renderGrid();
    });

    // Rendering a parsed page can still fail (corrupt content stream, canvas
    // error): surface it instead of leaving an unhandled rejection and a
    // canvas that no longer matches state.page. The failed render already
    // resized/cleared the canvas and committed its proxies, so also drop
    // those proxies and the stale overlay: without this the editor stays
    // interactive on a blank canvas and edits ride along on an invisible
    // page. Page nav / zoom / re-upload all re-run renderPage, which
    // repopulates everything on success.
    function renderFailed(err) {
        state.pdfPage = null;
        state.view = null;
        state.cssViewport = null;
        overlay.textContent = '';
        // Guides from a drag interrupted by the failure would otherwise
        // linger over the blanked canvas (pointermove is guarded now, so
        // nothing else would remove them until the next pointerup).
        clearGuides();
        showError('Could not render page ' + state.page +
            (err && err.message ? ': ' + err.message : '.'));
    }

    document.getElementById('pagePrev').addEventListener('click', function () {
        if (state.page > 1) { state.page--; renderPage().catch(renderFailed); }
    });
    document.getElementById('pageNext').addEventListener('click', function () {
        if (state.page < state.pageCount) { state.page++; renderPage().catch(renderFailed); }
    });

    function setScale(scale) {
        state.scale = clamp(scale, 0.25, 4);
        renderPage().catch(renderFailed);
    }
    document.getElementById('zoomIn').addEventListener('click', function () {
        setScale(state.scale * 1.25);
    });
    document.getElementById('zoomOut').addEventListener('click', function () {
        setScale(state.scale / 1.25);
    });
    zoomLabel.addEventListener('click', function () { setScale(1); });

    // "Upload" opens the native file picker directly — the file input can
    // stay inside the hidden upload panel (programmatic .click() works on
    // display:none inputs), so there is no intermediate toggle state.
    // Picking a new file RESETS the editor (loadFile wipes state.elements),
    // so when a document is already open, confirm first — the prompt names
    // the file and counts the placed elements so the loss is concrete.
    var uploadBtn = document.getElementById('uploadBtn');
    if (uploadBtn) {
        uploadBtn.addEventListener('click', function () {
            if (state.file && !window.confirm(
                'Upload another PDF? "' + state.file.name + '" will be closed' +
                (state.elements.length === 0 ? '.' :
                    ' and its ' + state.elements.length +
                    ' placed element' + (state.elements.length === 1 ? '' : 's') +
                    ' discarded.'))) {
                return;
            }
            fileInput.click();
        });
    }

    // -------------------------------------------------------------- download

    // Enter inside the form must NOT implicitly submit it: the Download
    // button is the submit button, so a stray Enter would start a surprise
    // download mid-edit. That covers every focused control EXCEPT textareas
    // (Enter means newline) and buttons (Enter means "activate me" — the
    // Download button itself must still submit). So selects (page picker,
    // dropdown value), checkboxes (placeholder / read-only / checked /
    // selected) and all input kinds are guarded, not just text fields.
    form.addEventListener('keydown', function (e) {
        if (e.key !== 'Enter') { return; }
        var t = e.target;
        if (!t || !t.tagName) { return; }
        if (t.tagName === 'TEXTAREA' || t.tagName === 'BUTTON') { return; }
        e.preventDefault();
    });

    form.addEventListener('submit', async function (e) {
        e.preventDefault();
        if (!state.file) {
            showError('Choose a PDF to edit first.');
            return;
        }

        // Mirror the server's text-required rules (PdfFormElementParser) so
        // an empty note or page text fails here with the same message
        // instead of costing a round-trip 400. The remaining rules (name
        // charset, uniqueness, the reserved "Off" state, option/range
        // limits) are NOT re-checked here — the server rejects those with a
        // clear per-element message that showError surfaces verbatim.
        for (var i = 0; i < state.elements.length; i++) {
            var el = state.elements[i];
            if ((el.kind === 'note' || el.kind === 'page-text') && !el.text.trim()) {
                showError('Element ' + (i + 1) + ': ' +
                    (el.kind === 'note' ? 'a sticky note needs text.' : 'page text needs content.'));
                return;
            }
            if (el.kind === 'text-field' && el.placeholder && !el.value.trim()) {
                showError('Element ' + (i + 1) +
                    ': a placeholder needs text — uncheck it for an empty value.');
                return;
            }
        }

        elementsField.value = JSON.stringify(state.elements.map(toDto));
        downloadBtn.disabled = true;
        downloadLabel.textContent = 'Editing\u2026';
        try {
            // The file input is cleared right after selection (so re-picking
            // the same file fires change — see the change handler), which
            // means it is EMPTY at submit time and FormData(form) would omit
            // the file part entirely → server 400 "Choose a PDF to edit
            // first." Send the in-memory File explicitly instead.
            var body = new FormData(form);
            body.set('file', state.file, state.file.name);
            var response = await fetch(window.location.href, {
                method: 'POST',
                body: body,
            });

            if (response.ok) {
                var blob = await response.blob();
                var disposition = response.headers.get('Content-Disposition') || '';
                var match = /filename\*=(?:UTF-8'')?([^;]+)/i.exec(disposition);
                var downloadName = match
                    ? decodeURIComponent(match[1].replace(/"/g, ''))
                    : 'document-edited.pdf';
                var link = document.createElement('a');
                link.href = URL.createObjectURL(blob);
                link.download = downloadName;
                document.body.appendChild(link);
                link.click();
                link.remove();
                // Safari/Firefox may start the blob download asynchronously;
                // revoking immediately can abort it.
                setTimeout(function () { URL.revokeObjectURL(link.href); }, 10000);
                showSuccess('Done \u2014 "' + downloadName + '" (' + formatBytes(blob.size) +
                    ') should start downloading.');
            } else {
                var message = 'The edit failed.';
                try {
                    var payload = await response.json();
                    if (payload && payload.error) {
                        message = payload.error;
                    }
                } catch (ignored) {
                    // non-JSON error response; keep the generic message
                }
                showError(message);
            }
        } catch (networkError) {
            showError('Network error: ' + networkError.message);
        } finally {
            downloadBtn.disabled = false;
            downloadLabel.textContent = 'Download';
        }
    });

    // Keep the stage from scrolling away mid-drag on touch devices.
    stage.addEventListener('touchstart', function (e) {
        if (drag) { e.preventDefault(); }
    }, { passive: false });
})();
