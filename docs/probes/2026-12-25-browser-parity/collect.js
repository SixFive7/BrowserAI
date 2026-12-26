// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

// What a page can read about the browser it is in, computed by the page and posted back to the
// server that sent it, so that a browser nobody drives is read the same way as one that is driven.
// Runs in Chromium and in Firefox. A reading that throws is recorded as the name of its error, and
// each group is posted on its own, so one that fails costs only itself.
'use strict';

const query = new URLSearchParams(location.search);
const run = query.get('run') ?? 'none';
const ports = JSON.parse(document.getElementById('ports').textContent);
const say = (text) => { const line = document.getElementById('progress'); if (line) line.textContent = text; };

const attempt = (read) => { try { const value = read(); return value === undefined ? 'undefined' : value; } catch (error) { return `threw ${error.name}`; } };
const within = (promise, ms, otherwise) => Promise.race([Promise.resolve(promise).catch((error) => `rejected ${error?.name ?? error}`), new Promise((resolve) => setTimeout(() => resolve(otherwise ?? `nothing within ${ms} ms`), ms))]);
const digest = async (data) => {
  const bytes = typeof data === 'string' ? new TextEncoder().encode(data) : data;
  return [...new Uint8Array(await crypto.subtle.digest('SHA-256', bytes))].slice(0, 12).map((byte) => byte.toString(16).padStart(2, '0')).join('');
};
const post = (group, value) => fetch(`/report?run=${encodeURIComponent(run)}&group=${group}&load=${performance.timeOrigin}&age=${Math.round(performance.now())}`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(value) });
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

const groups = {};

groups.identity = async () => {
  const high = navigator.userAgentData ? await within(navigator.userAgentData.getHighEntropyValues(['architecture', 'bitness', 'model', 'platformVersion', 'uaFullVersion', 'fullVersionList', 'wow64', 'formFactors']), 3000) : 'absent';
  return {
    userAgent: navigator.userAgent, appVersion: navigator.appVersion, platform: navigator.platform, vendor: navigator.vendor, vendorSub: navigator.vendorSub,
    product: navigator.product, productSub: navigator.productSub, oscpu: attempt(() => navigator.oscpu), buildID: attempt(() => navigator.buildID),
    webdriver: attempt(() => navigator.webdriver), webdriverOwn: Object.prototype.hasOwnProperty.call(navigator, 'webdriver'),
    webdriverGetter: attempt(() => String(Object.getOwnPropertyDescriptor(Navigator.prototype, 'webdriver')?.get)), documentWebdriverAttribute: document.documentElement.getAttribute('webdriver'),
    language: navigator.language, languages: navigator.languages.join(','), doNotTrack: attempt(() => navigator.doNotTrack), globalPrivacyControl: attempt(() => navigator.globalPrivacyControl),
    hardwareConcurrency: navigator.hardwareConcurrency, deviceMemory: attempt(() => navigator.deviceMemory), maxTouchPoints: navigator.maxTouchPoints, cookieEnabled: navigator.cookieEnabled, onLine: navigator.onLine,
    pdfViewerEnabled: attempt(() => navigator.pdfViewerEnabled), plugins: [...navigator.plugins].map((plugin) => plugin.name).join(','), mimeTypes: [...navigator.mimeTypes].map((type) => type.type).join(','),
    brands: attempt(() => JSON.stringify(navigator.userAgentData?.brands ?? 'absent')), mobile: attempt(() => navigator.userAgentData?.mobile), highEntropy: JSON.stringify(high),
    timezone: Intl.DateTimeFormat().resolvedOptions().timeZone, locale: Intl.DateTimeFormat().resolvedOptions().locale, dateSample: new Date(Date.UTC(2026, 0, 31, 13, 5)).toLocaleString(), numberSample: (1234567.891).toLocaleString(),
  };
};

groups.surface = async () => {
  const names = (object) => { const found = []; for (let at = object; at; at = Object.getPrototypeOf(at)) found.push(...Object.getOwnPropertyNames(at)); return [...new Set(found)].sort(); };
  const own = Object.getOwnPropertyNames(window).filter((name) => !/^\d+$/.test(name)).sort();
  const natives = ['permissions.query', 'getBattery', 'sendBeacon', 'javaEnabled'].map((path) => attempt(() => String(path.split('.').reduce((at, key) => at[key], navigator)))).join('|');
  const style = [...new Set([...names(document.documentElement.style), ...Array.from(getComputedStyle(document.documentElement))])].sort();
  return {
    windowNames: own, navigatorNames: names(navigator), documentNames: names(document), elementNames: names(document.createElement('div')), styleNames: style,
    chrome: typeof window.chrome, chromeKeys: attempt(() => Object.keys(window.chrome).sort().join(',')), chromeRuntime: attempt(() => typeof window.chrome.runtime), chromeApp: attempt(() => typeof window.chrome.app),
    modelContext: `${typeof navigator.modelContext}/${typeof document.modelContext}/${typeof window.ModelContext}`, automationNames: own.filter((name) => /^(cdc_|\$cdc|__webdriver|__selenium|__fxdriver|_selenium|__driver|__playwright|__pw|_phantom|callphantom|domautomation|juggler)/i.test(name)).join(',') || 'none',
    documentAutomationNames: Object.getOwnPropertyNames(document).filter((name) => /^(\$cdc|cdc_|__)/i.test(name)).join(',') || 'none', external: attempt(() => String(window.external)), natives: await digest(natives),
    consoleReadsStack: attempt(() => { let read = false; const error = new Error('probe'); Object.defineProperty(error, 'stack', { configurable: true, get() { read = true; return ''; } }); console.debug(error); return read; }),
    consoleReadsGetter: attempt(() => { let read = false; const node = document.createElement('div'); Object.defineProperty(node, 'id', { get() { read = true; return ''; } }); console.debug(node); return read; }),
    consoleReadsProxy: attempt(() => { let read = false; console.debug(Object.create(new Proxy({}, { ownKeys() { read = true; return []; }, get() { return undefined; } }))); return read; }),
    crossOriginIsolated: attempt(() => window.crossOriginIsolated), secureContext: window.isSecureContext, trustedTypes: typeof window.trustedTypes, sharedArrayBuffer: typeof window.SharedArrayBuffer,
  };
};

groups.media = async () => {
  const asks = ['prefers-color-scheme: dark', 'prefers-color-scheme: light', 'prefers-reduced-motion: reduce', 'prefers-reduced-transparency: reduce', 'prefers-reduced-data: reduce', 'prefers-contrast: more', 'prefers-contrast: no-preference',
    'forced-colors: active', 'inverted-colors: inverted', 'color-gamut: srgb', 'color-gamut: p3', 'color-gamut: rec2020', 'dynamic-range: high', 'video-dynamic-range: high', 'hover: hover', 'any-hover: hover', 'pointer: fine', 'pointer: coarse', 'any-pointer: fine', 'any-pointer: coarse',
    'display-mode: browser', 'scripting: enabled', 'monochrome: 0', 'update: fast', 'overflow-block: scroll', '-moz-platform: windows'];
  const result = Object.fromEntries(asks.map((ask) => [ask, matchMedia(`(${ask})`).matches]));
  const video = document.createElement('video');
  for (const type of ['video/mp4; codecs="avc1.42E01E"', 'video/mp4; codecs="hvc1.1.6.L93.B0"', 'video/mp4; codecs="av01.0.04M.08"', 'video/webm; codecs="vp9"', 'audio/mp4; codecs="mp4a.40.2"', 'audio/mp4; codecs="ec-3"', 'audio/flac', 'audio/ogg; codecs="opus"']) result[`plays ${type}`] = video.canPlayType(type) || 'no';
  for (const system of ['org.w3.clearkey', 'com.widevine.alpha', 'com.microsoft.playready.recommendation']) result[`drm ${system}`] = await within(navigator.requestMediaKeySystemAccess?.(system, [{ initDataTypes: ['cenc'], videoCapabilities: [{ contentType: 'video/mp4; codecs="avc1.42E01E"' }] }])?.then(() => 'granted') ?? 'absent', 4000);
  const devices = await within(navigator.mediaDevices?.enumerateDevices() ?? 'absent', 4000);
  result.mediaDevices = Array.isArray(devices) ? ['audioinput', 'audiooutput', 'videoinput'].map((kind) => `${kind}:${devices.filter((device) => device.kind === kind).length}`).join(',') : devices;
  result.mediaDeviceLabels = Array.isArray(devices) ? devices.filter((device) => device.label).length : devices;
  if (window.speechSynthesis) { for (let wait = 0; wait < 20 && speechSynthesis.getVoices().length === 0; wait++) await sleep(100); const voices = speechSynthesis.getVoices(); result.voices = voices.length; result.voicesHash = await digest(voices.map((voice) => `${voice.name}|${voice.lang}|${voice.localService}`).sort().join('\n')); }
  return result;
};

groups.permissions = async () => {
  const result = {};
  for (const name of ['geolocation', 'notifications', 'push', 'camera', 'microphone', 'clipboard-read', 'clipboard-write', 'midi', 'persistent-storage', 'background-sync', 'accelerometer', 'gyroscope', 'magnetometer', 'screen-wake-lock', 'storage-access', 'local-fonts', 'window-management', 'idle-detection', 'payment-handler', 'periodic-background-sync', 'top-level-storage-access']) {
    result[name] = await within(navigator.permissions.query(name === 'push' ? { name, userVisibleOnly: true } : { name }).then((status) => status.state), 3000);
  }
  result.notificationPermission = attempt(() => Notification.permission);
  return result;
};

groups.metrics = async () => {
  const scroller = document.createElement('div');
  scroller.style.cssText = 'width:100px;height:100px;overflow:scroll;position:absolute;left:-999px';
  document.body.append(scroller);
  const bar = scroller.offsetWidth - scroller.clientWidth;
  scroller.remove();
  let frames = 0;
  const began = performance.now();
  await within(new Promise((resolve) => { const step = () => { frames++; if (performance.now() - began < 1000) requestAnimationFrame(step); else resolve(); }; requestAnimationFrame(step); }), 1500);
  return {
    screen: `${screen.width}x${screen.height}`, available: `${screen.availWidth}x${screen.availHeight}`, availableAt: `${attempt(() => screen.availLeft)},${attempt(() => screen.availTop)}`, colorDepth: screen.colorDepth, pixelDepth: screen.pixelDepth, orientation: attempt(() => `${screen.orientation.type}/${screen.orientation.angle}`), isExtended: attempt(() => screen.isExtended),
    inner: `${innerWidth}x${innerHeight}`, outer: `${outerWidth}x${outerHeight}`, frame: `${outerWidth - innerWidth}x${outerHeight - innerHeight}`, at: `${screenX},${screenY}`, outerFitsScreen: outerWidth <= screen.width && outerHeight <= screen.height, innerIsScreen: innerWidth === screen.width && innerHeight === screen.height, devicePixelRatio, visualViewport: attempt(() => `${Math.round(visualViewport.width)}x${Math.round(visualViewport.height)}@${visualViewport.scale}`), scrollbar: bar,
    menubar: menubar.visible, toolbar: toolbar.visible, personalbar: personalbar.visible, statusbar: statusbar.visible, scrollbars: scrollbars.visible, hasFocus: document.hasFocus(), visibility: document.visibilityState, framesInOneSecond: frames,
    keyboardLock: typeof navigator.keyboard, connection: attempt(() => navigator.connection ? `${navigator.connection.type}/${navigator.connection.effectiveType}/${navigator.connection.saveData}` : 'absent'),
  };
};

groups.canvas = async () => {
  const draw = () => {
    const canvas = document.createElement('canvas');
    canvas.width = 420; canvas.height = 160;
    const pen = canvas.getContext('2d');
    const gradient = pen.createLinearGradient(0, 0, 420, 0);
    gradient.addColorStop(0, '#f60'); gradient.addColorStop(1, '#069');
    pen.fillStyle = gradient; pen.fillRect(0, 0, 420, 160);
    pen.fillStyle = '#fff'; pen.font = '18px Arial'; pen.fillText('Sphinx of black quartz, judge my vow 0123', 8, 28);
    pen.font = 'italic 16px "Times New Roman"'; pen.fillText('\u00c5ngstr\u00f6m \u4e2d\u6587 \u0439\u0446\u0443\u043a', 8, 56);
    pen.font = '28px "Segoe UI Emoji"'; pen.fillText('\u{1F600}\u{1F9ED}\u{1F1FA}\u{1F1F3}', 8, 96);
    pen.globalCompositeOperation = 'multiply'; for (const [x, colour] of [[300, '#f0f'], [330, '#0ff'], [360, '#ff0']]) { pen.fillStyle = colour; pen.beginPath(); pen.arc(x, 90, 34, 0, Math.PI * 2, true); pen.fill(); }
    pen.globalCompositeOperation = 'source-over'; pen.strokeStyle = '#123'; pen.lineWidth = 1.5; pen.bezierCurveTo(20, 120, 180, 60, 400, 150); pen.stroke();
    return canvas;
  };
  const one = draw(), two = draw();
  const pixels = one.getContext('2d').getImageData(0, 0, 420, 160).data;
  return { png: await digest(one.toDataURL('image/png')), pixels: await digest(pixels), jpeg: await digest(one.toDataURL('image/jpeg', 0.8)), webp: await digest(one.toDataURL('image/webp', 0.8)), twiceTheSame: one.toDataURL() === two.toDataURL(), textMetrics: await digest(JSON.stringify(['16px Arial', '16px serif', '16px monospace', '16px system-ui'].map((font) => { const pen = one.getContext('2d'); pen.font = font; const m = pen.measureText('Sphinx of black quartz'); return [m.width, m.actualBoundingBoxAscent, m.actualBoundingBoxDescent, m.fontBoundingBoxAscent]; }))) };
};

groups.webgl = async () => {
  const result = {};
  for (const kind of ['webgl', 'webgl2']) {
    const canvas = document.createElement('canvas');
    canvas.width = canvas.height = 64;
    const gl = canvas.getContext(kind, { preserveDrawingBuffer: true });
    if (!gl) { result[kind] = 'absent'; continue; }
    const info = gl.getExtension('WEBGL_debug_renderer_info');
    result[`${kind} vendor`] = info ? gl.getParameter(info.UNMASKED_VENDOR_WEBGL) : gl.getParameter(gl.VENDOR);
    result[`${kind} renderer`] = info ? gl.getParameter(info.UNMASKED_RENDERER_WEBGL) : gl.getParameter(gl.RENDERER);
    result[`${kind} version`] = `${gl.getParameter(gl.VERSION)} / ${gl.getParameter(gl.SHADING_LANGUAGE_VERSION)}`;
    result[`${kind} extensions`] = gl.getSupportedExtensions().sort().join(',');
    const numbers = [];
    for (const name in gl) if (/^(MAX_|ALIASED_|SUBPIXEL|SAMPLE|RED_BITS|DEPTH_BITS|STENCIL_BITS|ALPHA_BITS)/.test(name) && typeof gl[name] === 'number') { const value = gl.getParameter(gl[name]); if (value !== null) numbers.push(`${name}=${ArrayBuffer.isView(value) ? [...value].join('/') : value}`); }
    gl.getError();
    for (const shader of ['VERTEX_SHADER', 'FRAGMENT_SHADER']) for (const type of ['HIGH_FLOAT', 'MEDIUM_FLOAT', 'HIGH_INT']) { const format = gl.getShaderPrecisionFormat(gl[shader], gl[type]); numbers.push(`${shader}.${type}=${format.rangeMin}/${format.rangeMax}/${format.precision}`); }
    result[`${kind} limits`] = numbers.sort().join(',');
    result[`${kind} caveat`] = !document.createElement('canvas').getContext(kind, { failIfMajorPerformanceCaveat: true });
    const program = gl.createProgram();
    for (const [type, source] of [[gl.VERTEX_SHADER, 'attribute vec2 p; varying vec2 v; void main(){ v=p; gl_Position=vec4(p,0.,1.); }'], [gl.FRAGMENT_SHADER, 'precision highp float; varying vec2 v; void main(){ float a=sin(v.x*41.3)*cos(v.y*37.7); gl_FragColor=vec4(fract(a*13.17),fract(a*7.31+v.x),fract(exp(v.y)*3.7),1.); }']]) { const shader = gl.createShader(type); gl.shaderSource(shader, source); gl.compileShader(shader); gl.attachShader(program, shader); }
    gl.linkProgram(program); gl.useProgram(program);
    gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer()); gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW);
    gl.enableVertexAttribArray(0); gl.bindAttribLocation(program, 0, 'p'); gl.vertexAttribPointer(gl.getAttribLocation(program, 'p'), 2, gl.FLOAT, false, 0, 0);
    gl.drawArrays(gl.TRIANGLES, 0, 3);
    const pixels = new Uint8Array(64 * 64 * 4); gl.readPixels(0, 0, 64, 64, gl.RGBA, gl.UNSIGNED_BYTE, pixels);
    result[`${kind} image`] = await digest(pixels);
  }
  result.webgpu = await within((async () => {
    if (!navigator.gpu) return 'absent';
    const adapter = await navigator.gpu.requestAdapter();
    if (!adapter) return 'no adapter';
    const info = adapter.info ?? {};
    const limits = {}; for (const name in adapter.limits) limits[name] = String(adapter.limits[name]);
    return `${info.vendor}/${info.architecture}/${info.description}; fallback ${info.isFallbackAdapter ?? adapter.isFallbackAdapter}; features ${[...adapter.features].sort().join(',')}; limits ${await digest(JSON.stringify(limits))}; canvas ${navigator.gpu.getPreferredCanvasFormat()}`;
  })(), 8000);
  return result;
};

groups.fonts = async () => {
  const wanted = ['Arial', 'Arial Black', 'Bahnschrift', 'Calibri', 'Cambria', 'Cambria Math', 'Candara', 'Cascadia Code', 'Comic Sans MS', 'Consolas', 'Constantia', 'Corbel', 'Courier New', 'Ebrima', 'Franklin Gothic Medium', 'Gabriola', 'Gadugi', 'Georgia', 'HoloLens MDL2 Assets', 'Impact', 'Ink Free', 'Javanese Text', 'Leelawadee UI', 'Lucida Console', 'Lucida Sans Unicode', 'Malgun Gothic', 'Marlett', 'Microsoft Himalaya', 'Microsoft JhengHei', 'Microsoft New Tai Lue', 'Microsoft PhagsPa', 'Microsoft Sans Serif', 'Microsoft Tai Le', 'Microsoft YaHei', 'Microsoft Yi Baiti', 'MingLiU-ExtB', 'Mongolian Baiti', 'MS Gothic', 'MV Boli', 'Myanmar Text', 'Nirmala UI', 'Palatino Linotype', 'Segoe Fluent Icons', 'Segoe MDL2 Assets', 'Segoe Print', 'Segoe Script', 'Segoe UI', 'Segoe UI Emoji', 'Segoe UI Historic', 'Segoe UI Symbol', 'Segoe UI Variable', 'SimSun', 'Sitka Text', 'Sylfaen', 'Symbol', 'Tahoma', 'Times New Roman', 'Trebuchet MS', 'Verdana', 'Webdings', 'Wingdings', 'Yu Gothic', 'Twemoji Mozilla', 'Roboto', 'Helvetica', 'Helvetica Neue', 'Liberation Sans', 'DejaVu Sans', 'Noto Sans', 'Aptos', 'Ubuntu', 'Fira Code', 'MS Outlook'];
  const box = document.createElement('span');
  box.style.cssText = 'position:absolute;left:-9999px;font-size:72px;white-space:nowrap';
  box.textContent = 'mmMwWLliI0O&1 \u00e9\u4e2d';
  document.body.append(box);
  const measure = (family) => { box.style.fontFamily = family; const size = box.getBoundingClientRect(); return `${size.width.toFixed(3)}x${size.height.toFixed(3)}`; };
  const plain = Object.fromEntries(['serif', 'sans-serif', 'monospace', 'system-ui', 'cursive', 'fantasy', 'math', 'emoji', 'ui-monospace'].map((family) => [family, measure(family)]));
  const present = wanted.filter((name) => ['monospace', 'serif', 'sans-serif'].some((fallback) => measure(`"${name}",${fallback}`) !== plain[fallback]));
  const sizes = await digest(present.map((name) => `${name}:${measure(`"${name}"`)}`).join('\n'));
  box.remove();
  return { present: present.join(','), presentCount: present.length, presentSizes: sizes, generics: JSON.stringify(plain) };
};

groups.audio = async () => {
  const offline = new OfflineAudioContext(1, 5000, 44100);
  const tone = offline.createOscillator(); tone.type = 'triangle'; tone.frequency.value = 10000;
  const press = offline.createDynamicsCompressor(); tone.connect(press); press.connect(offline.destination); tone.start(0);
  const buffer = await within(offline.startRendering(), 5000);
  const live = new AudioContext();
  await sleep(300);
  const result = { offline: buffer.getChannelData ? await digest(new Uint8Array(buffer.getChannelData(0).buffer.slice(0))) : buffer, sampleRate: live.sampleRate, channels: live.destination.maxChannelCount, state: live.state, autoplayPolicy: attempt(() => navigator.getAutoplayPolicy('audiocontext')) };
  await live.close();
  return result;
};

groups.storage = async () => {
  const visit = Number(attempt(() => localStorage.getItem('parity-visits')) ?? 0) || 0;
  localStorage.setItem('parity-visits', String(visit + 1));
  const cookie = /parity-visit=([^;]*)/.exec(document.cookie)?.[1] ?? 'none';
  document.cookie = `parity-visit=visit${visit + 1}; max-age=86400; path=/; samesite=lax`;
  const earlier = navigator.serviceWorker ? (await within(navigator.serviceWorker.getRegistrations(), 3000)).length : 'absent';
  const controlled = !!navigator.serviceWorker?.controller;
  const registered = navigator.serviceWorker ? await within(navigator.serviceWorker.register('/worker.js').then(() => 'registered'), 5000) : 'absent';
  const caches1 = window.caches ? await within(caches.keys().then((keys) => keys.length), 3000) : 'absent';
  if (window.caches) await within(caches.open('parity'), 3000);
  const databases = await within(indexedDB.databases?.().then((list) => list.length) ?? 'absent', 3000);
  await within(new Promise((resolve) => { const open = indexedDB.open('parity', 1); open.onsuccess = () => { open.result.close(); resolve('opened'); }; open.onerror = () => resolve('error'); }), 3000);
  const estimate = await within(navigator.storage.estimate(), 3000);
  return { visitsBefore: visit, cookieBefore: cookie, workersBefore: earlier, controlledBefore: controlled, workerNow: registered, cachesBefore: caches1, databasesBefore: databases, quotaGiB: estimate.quota ? Math.round(estimate.quota / 2 ** 30) : estimate, persisted: await within(navigator.storage.persisted(), 3000), historyLength: history.length, referrer: document.referrer || 'none', navigationType: performance.getEntriesByType('navigation')[0]?.type, navigationEntries: attempt(() => navigation.entries().length) };
};

groups.behaviour = async () => {
  const result = {};
  const popup = attempt(() => window.open(`/blank?run=${run}`, '_blank', 'width=240,height=180'));
  result.popupWithoutClick = popup && typeof popup === 'object' ? 'opened' : `blocked (${popup})`;
  if (popup && typeof popup === 'object') { await sleep(500); attempt(() => popup.close()); }
  const before = location.href;
  let refused = 0;
  // Each change of address may become a line of the browsing history, so a person's own browser is not asked.
  if (query.has('own')) result.lastOf400UrlChanges = result.urlChangesThatThrew = 'not asked';
  else {
    // Chromium holds a page at 200 of them only while the page is younger than ten seconds.
    await post('urlChangesAt', { pageAgeMs: Math.round(performance.now()) });
    for (let index = 1; index <= 400; index++) { try { history.replaceState(null, '', `#flood${index}`); } catch { refused++; } }
    result.lastOf400UrlChanges = location.hash; result.urlChangesThatThrew = refused;
    attempt(() => history.replaceState(null, '', before));
  }
  const frame = document.createElement('iframe');
  frame.style.display = 'none';
  const told = new Promise((resolve) => addEventListener('message', (event) => { if (event.data?.thirdParty) resolve(event.data.thirdParty); }));
  frame.src = `http://localhost:${ports.http}/third?run=${run}`;
  document.body.append(frame);
  const third = await within(told, 5000);
  result.thirdPartyStorage = third.storage ?? third; result.thirdPartyCookie = third.cookie ?? third;
  const peer = window.RTCPeerConnection ? new RTCPeerConnection() : null;
  if (peer) {
    peer.createDataChannel('x');
    const kinds = new Set();
    peer.onicecandidate = (event) => { const text = event.candidate?.candidate; if (text) { const parts = text.split(' '); kinds.add(`${parts[7]}/${parts[2].toLowerCase()}/${/\.local$/.test(parts[4]) ? 'hidden address' : 'plain address'}`); } };
    await peer.setLocalDescription(await peer.createOffer());
    await sleep(1500);
    result.webrtcCandidates = [...kinds].sort().join(',') || 'none';
    result.webrtcCodecs = await digest(peer.localDescription.sdp.split('\n').filter((line) => /^a=(rtpmap|extmap|fmtp)/.test(line)).join('\n'));
    peer.close();
  }
  if (window.Worker) { const worker = new Worker('/thread.js'); result.workerAgent = await within(new Promise((resolve) => { worker.onmessage = (event) => resolve(event.data); }), 4000); worker.terminate(); }
  for (const [name, address] of [['pdf viewer page', 'chrome-extension://mhjfbmdgcfjbbpaeojofohoefgiehjai/index.html'], ['hangouts component', 'chrome-extension://nkeimhogjdpnpccoofpliimaahmaaome/manifest.json']]) result[`extension probe: ${name}`] = await within(fetch(address).then((answer) => `answered ${answer.status}`), 2000);
  result.clockStepMs = attempt(() => { const steps = new Set(); let last = performance.now(); for (let index = 0; index < 200000 && steps.size < 20; index++) { const now = performance.now(); if (now !== last) { steps.add((now - last).toFixed(4)); last = now; } } return Math.min(...[...steps].map(Number)); });
  return result;
};

groups.tls = async () => {
  // Each request fails on purpose: the server answers every hello with an alert, because the hello is all it reads.
  const outcomes = [];
  for (let index = 0; index < 6; index++) outcomes.push(await within(fetch(`https://localhost:${ports.hello}/hello?run=${run}&n=${index}`, { cache: 'no-store' }).then((answer) => `answered ${answer.status}`), 4000));
  const h2 = await within(fetch(`https://localhost:${ports.h2}/h2?run=${run}`, { cache: 'no-store' }).then((answer) => answer.text()), 5000);
  return { hellosAnswered: outcomes.filter((outcome) => outcome.startsWith('answered')).length, http2: typeof h2 === 'string' && h2.startsWith('{') ? 'answered' : `not reached: ${h2}` };
};

// Read again when everything else is read: a value that was still being set when the page started differs here.
groups.later = async () => { await sleep(1000); return { language: navigator.language, languages: navigator.languages.join(','), locale: Intl.DateTimeFormat().resolvedOptions().locale, timezone: Intl.DateTimeFormat().resolvedOptions().timeZone }; };

async function backForward() {
  // The second half of a back navigation: this page is left and come back to, and says whether it was kept whole.
  addEventListener('pageshow', async (event) => {
    if (!sessionStorage.getItem('parity-left')) return;
    sessionStorage.removeItem('parity-left');
    const entry = performance.getEntriesByType('navigation')[0];
    await post('backforward', { restoredWhole: event.persisted, navigationType: entry?.type, reasons: attempt(() => JSON.stringify(entry?.notRestoredReasons ?? null)) });
    await finish();
  });
}

// A browser that is somebody's own gets back what this page put in its profile, item by item and by name,
// because a cookie of this address is shared by every port of it.
async function clean() {
  localStorage.removeItem('parity-visits');
  sessionStorage.removeItem('parity-left');
  document.cookie = 'parity-visit=; max-age=0; path=/; samesite=lax';
  if (navigator.serviceWorker) for (const registration of await navigator.serviceWorker.getRegistrations()) await registration.unregister();
  if (window.caches) await caches.delete('parity');
  await new Promise((resolve) => { const ask = indexedDB.deleteDatabase('parity'); ask.onsuccess = ask.onerror = ask.onblocked = resolve; });
}

async function finish() {
  if (query.has('own')) await within(clean(), 5000);
  await post('done', { at: location.pathname });
  if (query.has('own')) { location.replace(`http://localhost:${ports.http}/clean?run=${encodeURIComponent(run)}`); return; }
  document.title = 'done';
  say('Done. Everything is read; you can close this tab.');
}

async function collect() {
  // What the page's first script read, before anything here ran, and the first word of every load that reads.
  await post('atStart', { ...atStart, navigation: performance.getEntriesByType('navigation')[0]?.type });
  const only = query.get('only')?.split(',');
  const order = Object.keys(groups).filter((name) => !only || only.includes(name));
  for (const [index, name] of order.entries()) {
    say(`Reading ${name}, ${index + 1} of ${order.length} ...`);
    let value;
    try { value = await groups[name](); } catch (error) { value = { failed: `${error.name}: ${error.message}` }; }
    await post(name, value);
  }
  if (only) { await finish(); return; }
  sessionStorage.setItem('parity-left', '1');
  location.href = `/away?run=${encodeURIComponent(run)}`;
}

await backForward();
if (!sessionStorage.getItem('parity-left')) await collect();
