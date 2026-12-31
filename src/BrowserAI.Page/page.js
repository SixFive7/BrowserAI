// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

'use strict';
(() => {
  const body = document.body;
  const main = document.getElementById('main');
  const banner = document.getElementById('banner');
  // What a press was answered with stays until the next press. A new state takes away every
  // other word, and one can come a moment after the answer. Told is the number of that press,
  // or 0.
  let told = 0;
  const say = (text, press = 0) => { banner.textContent = text; banner.hidden = false; told = press; };
  // An answer can come late, or not at all: what is said of a press takes away neither the
  // answer to a later one nor the page's last word. A later one that worked has no words, and
  // then a folder that did not open is still told: the sentence names it. Until is the press it
  // stays for, or 0 for words that a new state takes away.
  const reply = (press, text, until = press) => { if (press >= told && !finished) { say(text, until); } };
  const unanswered = body.dataset.unanswered;
  const subject = body.dataset.subject ? '&id=' + encodeURIComponent(body.dataset.subject) : '';
  const stream = new URL('events?tab=' + encodeURIComponent(body.dataset.tab) + '&page=' + encodeURIComponent(body.dataset.page) + subject, location.href);
  const on = {};
  const svg = 'http://www.w3.org/2000/svg';
  let finished = false;
  let presses = 0;
  let chosen = null;
  let folding = null;
  let pressing = false;
  let lifted = 0;
  let heldBack = null;
  let heldUsage = null;
  let drawn = '';
  // The time of day at which this page's own count began, by the PC's clock as it stood at the last
  // draw. An age goes on by that count, because the clock can be set while the page is open.
  let began = Date.now() - performance.now();

  const pad = (value) => String(value).padStart(2, '0');
  const left = (milliseconds) => {
    const seconds = Math.max(0, Math.ceil(milliseconds / 1000));
    const hours = Math.floor(seconds / 3600);
    const minutes = Math.floor((seconds % 3600) / 60);
    return hours > 0 ? hours + ':' + pad(minutes) + ':' + pad(seconds % 60) : minutes + ':' + pad(seconds % 60);
  };
  const tick = () => {
    for (const element of main.querySelectorAll('[data-ends-at]')) {
      element.textContent = left(Number(element.dataset.endsAt) - Date.now());
    }
    for (const element of main.querySelectorAll('[data-measured-at]')) {
      const age = began + performance.now() - Number(element.dataset.measuredAt);
      element.textContent = element.dataset.words + (age > Number(element.dataset.freshFor) ? ', ' + Math.floor(age / 60000) + ' min ago.' : '.');
    }
  };

  const point = () => {
    const box = document.getElementById('inspector');
    if (!box) { return; }
    const node = chosen ? document.getElementById('n-' + chosen) : null;
    if (!node) { box.classList.remove('pointing'); return; }
    const a = box.getBoundingClientRect();
    const b = node.getBoundingClientRect();
    box.style.setProperty('--notch', Math.max(24, Math.min(a.height - 24, b.top + b.height / 2 - a.top)) + 'px');
    box.classList.add('pointing');
  };

  const inspect = (key) => {
    chosen = key && main.querySelector('.node[data-inspect="' + key + '"]') ? key : null;
    for (const panel of main.querySelectorAll('.inspect')) { panel.hidden = panel.id !== 'inspect-' + chosen; }
    const none = document.getElementById('inspect-none');
    if (none) { none.hidden = chosen !== null; }
    for (const node of main.querySelectorAll('.node[data-inspect]')) { node.setAttribute('aria-pressed', String(node.dataset.inspect === chosen)); }
    hint();
    point();
  };

  // The line about the browser's question stands under the first folder link that shows. The
  // map's panels and the list each have such links, and the chosen card and the window's
  // width decide which of them show.
  const hint = () => {
    const words = body.dataset.linkHint;
    if (!words) { return; }
    const first = [...main.querySelectorAll('a[data-link]')].find((link) => link.offsetParent !== null);
    const line = main.querySelector('.link-hint') || document.createElement('p');
    if (!first) { line.remove(); return; }
    line.className = 'link-hint';
    line.textContent = words;
    const anchor = first.closest('.btn-row, .sess-actions, td') || first;
    if (anchor.tagName === 'TD') { anchor.appendChild(line); } else { anchor.after(line); }
  };

  const words = { w: 'On screen', h: 'Hidden', c: 'No browser', n: 'No browser', k: 'Kept' };
  const glyphOf = { w: 'window', h: 'hidden', c: 'closed', n: 'closed', k: 'bookmark' };
  const glyphs = '{{GLYPHS}}';
  const make = (name, attributes, into) => {
    const node = document.createElementNS(svg, name);
    for (const [key, value] of Object.entries(attributes)) { node.setAttribute(key, String(value)); }
    if (into) { into.appendChild(node); }
    return node;
  };
  const curve = (x1, y1, x2, y2) => {
    const middle = (x1 + x2) / 2;
    return 'M' + x1 + ' ' + y1 + ' C' + middle + ' ' + y1 + ' ' + middle + ' ' + y2 + ' ' + x2 + ' ' + y2;
  };
  const line = (into, x1, y1, x2, y2, kind, live) =>
    make('path', { d: curve(x1, y1, x2, y2), class: 'wire ' + kind + (live ? ' live' : '') }, into);
  const label = (into, x, y, kind) => {
    const group = make('g', { class: 'lab ' + kind }, into);
    const rect = make('rect', { x: 0, y: y - 10.5, height: 21, rx: 10.5 }, group);
    const text = make('text', { x: 0, y: y + 4 }, group);
    text.textContent = words[kind];
    const width = Math.ceil(text.getComputedTextLength()) + 31;
    const start = x - width / 2;
    rect.setAttribute('x', start);
    rect.setAttribute('width', width);
    const glyph = make('svg', { x: start + 6, y: y - 6.5, width: 13, height: 13, viewBox: '0 0 24 24', class: 'glyph ' + kind, fill: 'none', 'stroke-width': 2, 'stroke-linecap': 'round', 'stroke-linejoin': 'round' }, group);
    glyph.innerHTML = glyphs[glyphOf[kind]];
    text.setAttribute('x', start + 22);
  };
  const port = (into, x, y, kind, radius) => make('circle', { cx: x, cy: y, r: radius, class: 'port ' + kind }, into);
  const wires = () => {
    const map = document.getElementById('map');
    const into = document.getElementById('wires');
    if (!map || !into) { return; }
    while (into.firstChild) { into.removeChild(into.firstChild); }
    const hub = map.querySelector('.hub-cell');
    if (!hub) { return; }
    // A map taller than the room the inspector keeps below the page's top bar,
    // calc(100vh - 96px), takes BrowserAI's card from the middle of its column to the
    // top, where the stylesheet keeps it in view as the page scrolls.
    map.classList.toggle('tall', hub.offsetHeight > window.innerHeight - 96);
    const box = map.getBoundingClientRect();
    if (box.width === 0) { return; }
    const centre = hub.getBoundingClientRect();
    const hubLeft = centre.left - box.left;
    const hubRight = centre.right - box.left;
    into.setAttribute('viewBox', '0 0 ' + box.width + ' ' + box.height);
    const named = [];
    const ports = make('g', { class: 'ports' });
    for (const row of map.querySelectorAll('.left[data-row]')) {
      const from = (row.querySelector('.node, .ghost') || row).getBoundingClientRect();
      const y = from.top + from.height / 2 - box.top;
      const live = row.dataset.live === '1';
      const key = row.dataset.row;
      if (row.querySelector('.node')) {
        const strands = (row.dataset.line || 'n').split(' ');
        const half = make('g', { class: 'route', 'data-row': key, 'data-part': 'left' }, into);
        strands.forEach((kind, index) => {
          const offset = (index - (strands.length - 1) / 2) * 6;
          line(half, from.right - box.left, y + offset, hubLeft, y + offset, kind, live);
          port(ports, hubLeft, y + offset, kind, strands.length > 1 ? 3.5 : 4.5);
        });
      }
      const right = map.querySelector('.right[data-row="' + key + '"]');
      if (!right) { continue; }
      const sessions = [...right.querySelectorAll('.node')];
      const fan = make('g', { class: 'route', 'data-row': key, 'data-part': 'right' }, into);
      for (const session of sessions) {
        const to = session.getBoundingClientRect();
        const x2 = to.left - box.left;
        const y2 = to.top + to.height / 2 - box.top;
        line(fan, hubRight, y, x2, y2, session.dataset.line, live);
        named.push([(hubRight + x2) / 2, (y + y2) / 2, session.dataset.line]);
      }
      const none = right.querySelector('.none');
      if (sessions.length === 0 && none) {
        const to = none.getBoundingClientRect();
        const x2 = to.left - box.left - 6;
        const y2 = to.top + to.height / 2 - box.top;
        line(fan, hubRight, y, x2, y2, 'n', false);
        named.push([(hubRight + x2) / 2, (y + y2) / 2, 'n']);
      }
      if (sessions.length > 0 || none) {
        const kinds = new Set(sessions.map((session) => session.dataset.line));
        port(ports, hubRight, y, sessions.length === 0 ? 'n' : kinds.size === 1 ? [...kinds][0] : 'mixed', 4.5);
      }
    }
    const labels = make('g', { class: 'labels' }, into);
    for (const [x, y, kind] of named) { label(labels, x, y, kind); }
    into.appendChild(ports);
  };
  const samples = () => {
    for (const box of main.querySelectorAll('svg[data-sample]')) {
      while (box.firstChild) { box.removeChild(box.firstChild); }
      const width = Number(box.getAttribute('width'));
      const middle = Number(box.getAttribute('height')) / 2;
      const kind = box.dataset.sample;
      make('path', { d: 'M2 ' + middle + ' L' + (width - 2) + ' ' + middle, class: 'wire ' + kind }, box);
      if (!box.classList.contains('mini')) { label(box, width / 2, middle, kind); }
    }
  };

  const columnOf = (node) => (node.classList.contains('hub') ? 1 : node.closest('.left') ? 0 : 2);
  const middleOf = (node) => { const b = node.getBoundingClientRect(); return b.top + b.height / 2; };
  const rowOf = (node) => { const cell = node.closest('[data-row]'); return cell ? cell.dataset.row : null; };
  // The card the arrow keys last left for BrowserAI's, whose column runs the map's
  // whole height: a step on from BrowserAI starts from that card's row.
  let cameFrom = '';
  const toward = (from, key) => {
    const back = from.classList.contains('hub') && cameFrom ? document.getElementById(cameFrom) : null;
    const origin = back || from;
    const ay = middleOf(origin);
    const row = rowOf(origin);
    const column = columnOf(from);
    let best = null;
    let distance = Infinity;
    for (const node of main.querySelectorAll('#map .node')) {
      if (node === from) { continue; }
      const by = middleOf(node);
      const other = columnOf(node);
      let d = Infinity;
      if (key === 'ArrowUp' && other === column && by < ay) { d = ay - by; }
      if (key === 'ArrowDown' && other === column && by > ay) { d = by - ay; }
      // A step across keeps to the row it starts from, where that row has a card there.
      if ((key === 'ArrowLeft' && other === column - 1) || (key === 'ArrowRight' && other === column + 1)) {
        d = Math.abs(by - ay) + (row !== null && rowOf(node) === row ? 0 : 1e7);
      }
      if (d < distance) { distance = d; best = node; }
    }
    return best;
  };

  // Where something stands, as the steps down to it from the nearest element with an id,
  // which finds the same place in a new state: each end of what a person has selected, and
  // what has the keyboard's focus.
  const placeOf = (node) => {
    const steps = [];
    for (; !node.id; node = node.parentNode) { steps.unshift([...node.parentNode.childNodes].indexOf(node)); }
    return { id: node.id, steps };
  };
  const nodeAt = (place) => place.steps.reduce((node, step) => (node ? node.childNodes[step] : null), document.getElementById(place.id));
  const wordsOf = (text) => text.replace(/[\d:]+/g, '');
  const selected = () => {
    const marked = getSelection();
    if (marked.isCollapsed || !main.contains(marked.anchorNode) || !main.contains(marked.focusNode)) { return null; }
    return { text: marked.toString(), from: placeOf(marked.anchorNode), first: marked.anchorOffset, to: placeOf(marked.focusNode), last: marked.focusOffset };
  };
  // Put back only where it selects the same words again: a figure in them may have moved on.
  const select = (kept) => {
    const from = nodeAt(kept.from);
    const to = nodeAt(kept.to);
    const lengthOf = (node) => (node.nodeType === Node.TEXT_NODE ? node.length : node.childNodes.length);
    if (!from || !to || kept.first > lengthOf(from) || kept.last > lengthOf(to)) { return; }
    getSelection().setBaseAndExtent(from, kept.first, to, kept.last);
    if (wordsOf(getSelection().toString()) !== wordsOf(kept.text)) { getSelection().removeAllRanges(); }
  };

  // A state that differs from the one drawn in its countdowns' ends alone moves those ends
  // and leaves the page as it stands: while a call runs, the end of its session's
  // countdown moves every second. One that says exactly the same is drawn, which puts back
  // what the page itself had changed.
  const still = (html) => html.replace(/(data-ends-at=")-?\d+(">)[^<]*/g, '$1$2');
  const moveEnds = (html) => {
    if (html === drawn || still(html) !== still(drawn)) { return false; }
    const next = document.createElement('template');
    next.innerHTML = html;
    const ends = next.content.querySelectorAll('[data-ends-at]');
    main.querySelectorAll('[data-ends-at]').forEach((element, index) => { element.dataset.endsAt = ends[index].dataset.endsAt; });
    tick();
    return true;
  };

  const draw = (state) => {
    const running = document.getElementById('running');
    if (running && state.running) { running.textContent = state.running; }
    if (!moveEnds(state.html)) { drawAll(state.html); }
    drawn = state.html;
    if (!finished && !told) { banner.hidden = true; }
  };

  const drawAll = (html) => {
    const came = cameFrom;
    const active = document.activeElement;
    const focused = active && active !== main && main.contains(active) ? placeOf(active) : null;
    const open = [...main.querySelectorAll('details[open]')].map((element) => element.id).filter((id) => id);
    const scrolled = document.getElementById('inspector') ? document.getElementById('inspector').scrollTop : 0;
    const kept = selected();
    main.innerHTML = html;
    began = Date.now() - performance.now();
    for (const id of open) {
      const element = document.getElementById(id);
      if (element && element.tagName === 'DETAILS') { element.open = true; }
    }
    tick();
    samples();
    // The lines before the choice: drawing them marks a tall map, which moves BrowserAI's
    // card, and the inspector points at a card where it is.
    wires();
    inspect(chosen);
    // The inspector is a new element with every state, so it is put back where it was
    // scrolled to.
    const box = document.getElementById('inspector');
    if (box) { box.scrollTop = scrolled; }
    // A link in the changelog's text has no id, and is found by its place. Something else can
    // stand there by now.
    const again = focused ? nodeAt(focused) : null;
    if (again && (active.id || again.isEqualNode(active))) { again.focus({ preventScroll: true }); }
    if (kept) { select(kept); }
    // A new state keeps the row the arrow keys came into BrowserAI's column from, as it
    // keeps the focus.
    cameFrom = came;
  };

  // A state is held back while a notice folds away and while something is pressed, and
  // the newest one held is drawn once neither is so. Figures that came after it are shown again
  // then: the state has the older ones, and the next reading is seconds away.
  const release = () => {
    if (folding || pressing || heldBack === null) { return; }
    const state = heldBack;
    const usage = heldUsage;
    heldBack = null;
    heldUsage = null;
    draw(state);
    if (usage) { on.usage(usage); }
  };

  on.state = (state) => {
    heldBack = state;
    heldUsage = null;
    release();
  };

  // A click counts only where the press and the release meet the same element, and a
  // state replaces them all, so a state waits while something is pressed. The click
  // follows the release within the same task, so the state waits for the task after it.
  // A release this page is not told of ends with the next move of a pointer that holds
  // nothing, or when the window loses the keyboard.
  const press = () => {
    clearTimeout(lifted);
    lifted = 0;
    pressing = true;
  };
  const letGo = () => {
    clearTimeout(lifted);
    lifted = 0;
    if (!pressing) { return; }
    pressing = false;
    setTimeout(release, 0);
  };
  document.addEventListener('pointerdown', (event) => { if (event.button === 0) { press(); } });
  // A finger's click comes in a task of its own after the release, because the browser
  // first makes sure that it was a tap: the state waits for the click, or for as long as
  // one can take where none comes.
  document.addEventListener('pointerup', (event) => {
    if (event.pointerType === 'mouse' || !pressing) { letGo(); return; }
    clearTimeout(lifted);
    lifted = setTimeout(letGo, '{{TAP}}');
  });
  document.addEventListener('click', letGo, true);
  document.addEventListener('pointercancel', letGo);
  document.addEventListener('pointermove', (event) => { if (event.buttons === 0 && !lifted) { letGo(); } }, { passive: true });
  document.addEventListener('keyup', (event) => { if (event.key === ' ') { letGo(); } });
  window.addEventListener('blur', letGo);

  on.usage = (usage) => {
    if (heldBack !== null) { heldUsage = usage; }
    const caption = document.getElementById('usage-caption');
    if (caption) { caption.textContent = usage.caption; }
    for (const element of main.querySelectorAll('[data-usage]')) {
      // A session that the reading does not have would otherwise keep its last figures.
      const words = usage.text[element.dataset.usage] ?? (element.dataset.usage.startsWith('s:') ? usage.text['no-session'] : undefined);
      if (words !== undefined) { element.textContent = words; }
    }
    for (const element of main.querySelectorAll('[data-usage-chart]')) {
      const chart = usage.charts[element.dataset.usageChart];
      if (chart !== undefined) { element.innerHTML = chart; }
    }
  };

  const fold = (button) => {
    const notice = button.closest('.fold');
    if (!notice) { return; }
    notice.classList.add('gone');
    void getComputedStyle(notice).opacity;
    folding = Promise.allSettled(notice.getAnimations().map((animation) => animation.finished)).then(() => {
      folding = null;
      release();
    });
  };

  on.superseded = () => {
    finished = true;
    window.close();
    say('A newer BrowserAI tab replaced this one, and this one has stopped. You can close it.');
  };

  on.closing = (last) => {
    finished = true;
    say(last.sentence);
  };

  // The stream is a WebSocket: a browser gives every tab one of its own, and opens only
  // six event streams to one address over all its tabs. The time between two tries is by the
  // page's own count, because the wait would get longer by as much as the PC's clock is set back.
  let tried = performance.now();
  const connect = (answered) => {
    const address = new URL(stream);
    address.protocol = 'ws:';
    const socket = new WebSocket(address);
    let opened = false;
    socket.onopen = () => { opened = true; };
    socket.onmessage = (message) => {
      const { event, data } = JSON.parse(message.data);
      const take = on[event];
      take(data);
    };
    socket.onclose = () => {
      if (finished) { return; }
      // BrowserAI just answered over HTTP and the WebSocket did not open: something between
      // the two lets the one through and not the other, so the page says that it stands still.
      if (answered && !opened) { say('Something on this PC, such as security software, keeps this page from staying up to date. Reload it to see how things are now.'); }
      setTimeout(again, Math.max(0, tried + '{{RETRY}}' - performance.now()));
    };
  };

  // Asked over HTTP first, because a WebSocket that fails does not say why. No answer means
  // that BrowserAI is gone, and is asked again; 426 means that it takes the WebSocket;
  // any other answer means that it runs and does not know this tab, which ends the asking.
  const again = async () => {
    tried = performance.now();
    const answer = await fetch(stream, { cache: 'no-store' }).catch(() => null);
    if (answer?.status === 426) { connect(true); return; }
    say(unanswered);
    if (answer === null) { setTimeout(again, '{{RETRY}}'); }
  };

  connect(false);
  setInterval(tick, 1000);

  document.addEventListener('click', async (event) => {
    const card = event.target.closest('[data-inspect]');
    if (card) {
      const key = card.dataset.inspect;
      // A card on the map, BrowserAI's whole column included, and not a pick in the inspector.
      const onMap = card.closest('#map') !== null;
      inspect(chosen === key && onMap ? null : key);
      if (!onMap && chosen) { document.getElementById('n-' + chosen).focus(); }
      return;
    }
    const button = event.target.closest('button[data-action]');
    if (!button || finished) { return; }
    if (button.dataset.action === 'dismiss-notice') { fold(button); }
    const request = { ...button.dataset };
    const mine = ++presses;
    if (told) { told = 0; banner.hidden = true; }
    button.disabled = true;
    try {
      const response = await fetch('action', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(request) });
      if (!response.ok) { reply(mine, 'BrowserAI did not take that request.'); }
      // An answer with words says what did not work. One without has nothing to say.
      if (response.status === 200) { reply(mine, await response.text()); }
    } catch {
      reply(mine, unanswered, 0);
    } finally {
      button.disabled = false;
    }
  });

  document.addEventListener('focusin', () => { cameFrom = ''; });

  document.addEventListener('keydown', (event) => {
    // The space bar presses a button until it is let go, as a pointer does.
    if (event.key === ' ' && event.target.closest && event.target.closest('button, summary')) { press(); }
    if (event.key === 'Escape' && chosen !== null) { inspect(null); return; }
    const node = event.target.closest ? event.target.closest('#map .node') : null;
    if (!node || !['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight'].includes(event.key)) { return; }
    const next = toward(node, event.key);
    if (next) {
      event.preventDefault();
      next.focus();
      cameFrom = next.classList.contains('hub') ? node.id : '';
    }
  });

  window.addEventListener('resize', () => { samples(); wires(); hint(); point(); });
  window.addEventListener('scroll', point, { passive: true });
  tick();
  samples();
  wires();
  const pressed = main.querySelector('.node[aria-pressed="true"]');
  inspect(pressed ? pressed.dataset.inspect : null);
  if (pressed) { pressed.scrollIntoView({ block: 'nearest' }); }
  const row = main.querySelector('.sess.chosen');
  if (row && row.offsetParent !== null) { row.scrollIntoView({ block: 'nearest' }); }
})();
