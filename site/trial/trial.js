'use strict';
const $ = id => document.getElementById(id);
const say = (id, text, how = '') => { $(id).textContent = text; $(id).className = `state ${how}`; };

// What happened on this device. It stays here until it is copied.
let log = {};
try { log = JSON.parse(localStorage.getItem('loom-trial') || '{}'); } catch { }
function note(key, value) {
  log[key] = value;
  try { localStorage.setItem('loom-trial', JSON.stringify(log)); } catch { }
  const home = matchMedia('(display-mode: standalone)').matches || navigator.standalone === true;
  $('results').textContent = [`Browser: ${navigator.userAgent}`, `Opened from the home screen: ${home ? 'yes' : 'no'}`,
    ...Object.entries(log).filter(([k]) => k !== 'first').map(([k, v]) => `${k}: ${v}`)].join('\n');
}
const count = key => note(key, (Number(log[key]) || 0) + 1);

// What the browser and the phone allow on the local network. The page can ask about its own permission. Android's permission for the whole
// browser can't be seen from here, so the page explains it on every phone that has it. The usual browser name hides the real version.
let android = 0, allowed = 'not said';
async function network() {
  const real = await navigator.userAgentData?.getHighEntropyValues?.(['platformVersion', 'fullVersionList']).catch(() => null);
  if (real?.platformVersion) note('System', `${real.platform} ${real.platformVersion}`);
  if (real?.platform === 'Android') android = parseInt(real.platformVersion) || 0;
  for (const name of ['local-network', 'local-network-access']) try {
    const p = await navigator.permissions.query({ name });
    const tell = () => { note('This page may reach nearby devices', allowed = p.state === 'prompt' ? 'not asked yet' : p.state); help(); };
    p.onchange = tell;
    tell();
    return;
  } catch { }
  note('This page may reach nearby devices', 'the browser doesn\'t say');
  help();
}
function help(failed = false) {
  $('blocked').hidden = allowed !== 'denied';
  $('nearby').hidden = !(android >= 17 || failed && /Android/.test(navigator.userAgent));
}

// Reaching for a local address makes the browser ask, and since Android 17 the browser then asks the phone too. Nothing has to answer at that address.
// A phone that blocks it gives up at once, while an address that nobody has takes seconds.
$('ask').onclick = async () => {
  $('ask').disabled = true;
  say('asked', 'Checking. If you are asked about nearby devices or your local network, choose Allow.');
  const reach = async most => {
    const stop = new AbortController(), timer = setTimeout(() => stop.abort(), most), began = Date.now();
    let end = 'something answered';
    try { await fetch('http://192.168.255.254:5299/', { mode: 'no-cors', cache: 'no-store', targetAddressSpace: 'local', signal: stop.signal }); }
    catch (e) { end = e.name === 'AbortError' ? 'no answer' : 'refused or no answer'; }
    clearTimeout(timer);
    return [end, ((Date.now() - began) / 1000).toFixed(1)];
  };
  // The first one waits for whoever answers the questions, so only the second one is timed.
  await reach(45000);
  const [end, took] = await reach(6000);
  note('Nearby devices check', `${end} after ${took} seconds`);
  if (allowed === 'denied') say('asked', 'This page was not allowed to reach nearby devices. See the steps above.', 'bad');
  else if (end !== 'something answered' && took < 1) say('asked', "It was refused at once. Either this device isn't on Wi-Fi or a hotspot, or something on it blocks nearby devices, such as a VPN, an ad blocker or the setting above.", 'bad');
  else say('asked', 'Nothing blocked it straight away. Go on with parts 3 and 4.', 'good');
  $('ask').disabled = false;
};

// 1. Opening with no internet
async function online() {
  const stop = new AbortController(), timer = setTimeout(() => stop.abort(), 6000);
  try { return (await fetch(`manifest.webmanifest?online=${Date.now()}`, { cache: 'no-store', signal: stop.signal })).ok; }
  catch { return false; }
  finally { clearTimeout(timer); }
}
async function start() {
  note('Version of this page', 5);
  await network();
  const before = log.first;
  if (!before) note('first', new Date().toISOString());
  note('Kept from an earlier visit', before ? `yes, ${Math.floor((Date.now() - Date.parse(before)) / 864e5)} days old` : 'first visit');
  if (!('serviceWorker' in navigator)) {
    say('ready', "This browser can't keep the page for offline use.", 'bad');
    note('Ready for offline', 'no, not supported');
  } else try {
    await navigator.serviceWorker.register('sw.js');
    await navigator.serviceWorker.ready;
    say('ready', 'Ready for offline. Everything this page needs is on this device.', 'good');
    note('Ready for offline', 'yes');
  } catch (e) {
    say('ready', "This device couldn't keep the page for offline use. Reload it while you have internet.", 'bad');
    note('Ready for offline', `no, ${e.name}`);
  }
  if (navigator.storage?.persist) note('Browser promised to keep the data', await navigator.storage.persist().catch(() => false) ? 'yes' : 'no');
  if (await online()) say('opened', 'This device has internet right now, so this opening doesn\'t count as offline.');
  else {
    count('Times opened with no internet');
    say('opened', 'It opened with no internet.', 'good');
  }
}

// Codes on the screen
function code(where, text) {
  const qr = qrcode(0, 'L');
  qr.addData(text, 'Byte');
  qr.make();
  const box = document.createElement('div');
  box.className = 'code';
  box.innerHTML = qr.createSvgTag({ cellSize: 4, margin: 16, scalable: true });
  box.setAttribute('role', 'img');
  box.setAttribute('aria-label', 'A code for the other device to scan');
  $(where).append(box);
}

// The camera. It stays on until the next one is needed, because some browsers only tell a direct link the
// phone's address on the hotspot while the page may use the camera.
let stream = null;
async function camera() {
  if (stream?.getTracks().every(t => t.readyState === 'live')) return stream;
  return stream = await navigator.mediaDevices.getUserMedia({ video: { facingMode: 'environment', width: { ideal: 1280 } } });
}
function cameraOff() { stream?.getTracks().forEach(t => t.stop()); stream = null; }
let scanning = false;
async function scan(aim, prefix) {
  const from = await camera(), video = $('video'), canvas = document.createElement('canvas'), draw = canvas.getContext('2d', { willReadFrequently: true });
  $('aim').textContent = aim;
  $('camera').showModal();
  video.srcObject = from;
  await video.play();
  scanning = true;
  const began = Date.now();
  try {
    while (scanning) {
      const w = video.videoWidth, h = video.videoHeight;
      if (w) {
        const size = Math.min(1, 900 / Math.max(w, h));
        [canvas.width, canvas.height] = [Math.round(w * size), Math.round(h * size)];
        draw.drawImage(video, 0, 0, canvas.width, canvas.height);
        const found = jsQR(draw.getImageData(0, 0, canvas.width, canvas.height).data, canvas.width, canvas.height, { inversionAttempts: 'dontInvert' });
        if (found?.data.startsWith(prefix)) {
          note('Last scan took', `${Math.round((Date.now() - began) / 1000)} seconds`);
          return found.data.slice(prefix.length);
        }
        if (found?.data) $('aim').textContent = `That is a different code. ${aim}`;
      }
      await new Promise(r => setTimeout(r, 120));
    }
    return null;
  } finally {
    scanning = false;
    video.srcObject = null;
    $('camera').close();
  }
}
const why = e => e.name === 'NotAllowedError' ? 'The camera is blocked for this page. Allow it in the browser\'s settings and try again.'
  : e.name === 'NotFoundError' ? 'This device has no camera that the page can use.' : `Something went wrong: ${e.message}`;

// 2. The locked handout. In the app only the GM's device would have the key. Here both sides are one page.
const key = '13huigfRI1AH0b6m5QpKMAdG_eJKcHvyxOLahcabNYw';
const bytes = text => Uint8Array.from(atob(text.replace(/-/g, '+').replace(/_/g, '/')), c => c.charCodeAt(0));
$('show-key').onclick = () => { $('key').replaceChildren(); code('key', `LOOMKEY:${key}`); };
$('scan-key').onclick = async () => {
  try {
    const got = await scan("Point the camera at the code on the GM's screen.", 'LOOMKEY:');
    if (!got) return;
    const locked = new Uint8Array(await (await fetch('handout.locked')).arrayBuffer());
    const opener = await crypto.subtle.importKey('raw', bytes(got), 'AES-GCM', false, ['decrypt']);
    const open = await crypto.subtle.decrypt({ name: 'AES-GCM', iv: locked.slice(0, 12) }, opener, locked.slice(12));
    const picture = new Image();
    picture.alt = 'A map called The Empty Ferry';
    picture.src = URL.createObjectURL(new Blob([open], { type: 'image/svg+xml' }));
    $('handout').replaceChildren(picture);
    const without = !await online();
    say('unlocked', `Unlocked${without ? ' with no internet' : ''}.`, 'good');
    note('Handout unlocked', without ? 'yes, with no internet' : 'yes, with internet');
  } catch (e) {
    say('unlocked', why(e), 'bad');
    note('Handout unlocked', `no, ${e.name}`);
  } finally { cameraOff(); }
};

// 3. A direct link. There is no server to introduce the two devices, so each shows the other what it needs in a code.
const kind = c => c.endsWith('.local') ? 'hidden name' : c.includes(':') ? 'IPv6 address' : 'plain address';
// A phone that is the hotspot may offer only its mobile address, which nobody on the hotspot can reach. Comparing the two sides shows that.
// Only the kind of network is noted, never the address.
const plain = ways => ways.map(w => w[0]).filter(a => /^\d+\.\d+\.\d+\.\d+$/.test(a));
const net = a => a.split('.').slice(0, 3).join('.');
const sort = a => a.startsWith('192.168.') ? '192.168 (usual for Wi-Fi)' : a.startsWith('172.20.10.') ? '172.20.10 (iPhone hotspot)' : /^10\./.test(a) ? '10 (Wi-Fi or mobile)'
  : /^172\.(1[6-9]|2\d|3[01])\./.test(a) ? '172.16 (Wi-Fi or a program on a computer)' : 'another kind (usually mobile)';
let mine = [], theirWays = [], unreachable = false;
function compare(ways) {
  const theirs = plain(ways);
  unreachable = mine.length > 0 && theirs.length > 0 && !theirs.some(t => mine.some(m => net(m) === net(t)));
  note('Networks the other device gave', theirs.map(sort).join(', ') || 'hidden');
  note('Both gave an address on the same network', !mine.length || !theirs.length ? "can't tell, one is hidden" : unreachable ? 'no' : 'yes');
}
function pack(sdp) {
  const one = r => sdp.match(r)?.[1] ?? '';
  const ways = [...sdp.matchAll(/^a=candidate:\S+ 1 udp (\d+) (\S+) (\d+) typ host/gim)].map(m => [m[2], +m[3], +m[1]])
    .filter(([a]) => !/^(fe80|::1|127\.)/i.test(a)).slice(0, 5);
  note('How this device gave its address', [...new Set(ways.map(w => kind(w[0])))].join(', ') || 'no address found');
  mine = plain(ways);
  note('Networks this device gave', mine.map(sort).join(', ') || 'hidden');
  return JSON.stringify([one(/^a=ice-ufrag:(.+?)\r?$/m), one(/^a=ice-pwd:(.+?)\r?$/m), one(/^a=fingerprint:sha-256 (.+?)\r?$/im).replaceAll(':', ''), one(/^a=mid:(.+?)\r?$/m), ways]);
}
function unpack(text, setup) {
  const [user, pass, print, mid, ways] = JSON.parse(text);
  theirWays = ways;
  if (setup === 'active') compare(ways);
  return ['v=0', 'o=- 1 2 IN IP4 127.0.0.1', 's=-', 't=0 0', `a=group:BUNDLE ${mid}`, 'm=application 9 UDP/DTLS/SCTP webrtc-datachannel', 'c=IN IP4 0.0.0.0',
    `a=ice-ufrag:${user}`, `a=ice-pwd:${pass}`, `a=fingerprint:sha-256 ${print.match(/../g).join(':')}`, `a=setup:${setup}`, `a=mid:${mid}`, 'a=sctp-port:5000', 'a=max-message-size:262144',
    ...ways.map(([address, port, first], i) => `a=candidate:${i + 1} 1 udp ${first} ${address} ${port} typ host`), ''].join('\r\n');
}
const gathered = pc => new Promise(done => {
  if (pc.iceGatheringState === 'complete') return done();
  pc.onicegatheringstatechange = () => pc.iceGatheringState === 'complete' && done();
  setTimeout(done, 5000);
});
const links = [];
let lights = null;
function link(who) {
  const pc = new RTCPeerConnection({ iceServers: [] }), line = pc.createDataChannel('table', { negotiated: true, id: 0 });
  const l = { who, pc, line, began: 0, last: 0, lost: false, box: document.createElement('p') };
  l.box.className = 'state';
  line.onopen = () => {
    l.began = l.last = Date.now();
    links.push(l);
    $('links').append(l.box);
    $('step').replaceChildren();
    $('talk').hidden = false;
    count('Direct links made');
    say('link', `Linked to ${who}.`, 'good');
    cameraOff();
    // Without this the screen turns off, and most phones then stop the page.
    navigator.wakeLock?.request('screen').then(w => lights = w).catch(() => { });
  };
  line.onmessage = e => {
    l.last = Date.now();
    if (e.data === '.') return;
    count('Test messages received');
    const item = document.createElement('li');
    item.textContent = `From ${who}: ${e.data}`;
    $('heard').prepend(item);
  };
  return l;
}
const waiting = l => {
  // Tells a device that nothing leaves from one that gets no answer.
  const look = setInterval(async () => {
    if (l.began || l.pc.connectionState === 'closed') return clearInterval(look);
    let sent = 0, answers = 0, heard = 0;
    (await l.pc.getStats()).forEach(s => {
      if (s.type === 'candidate-pair') [sent, answers, heard] = [sent + (s.requestsSent || 0), answers + (s.responsesReceived || 0), heard + (s.requestsReceived || 0)];
    });
    if (l.pc.remoteDescription) note('While linking', `${sent} tries sent, ${answers} answered, ${heard} heard from the other device`);
    if (l.pc.connectionState === 'failed') clearInterval(look);
  }, 1000);
  l.pc.onconnectionstatechange = () => {
    note('Last state of a direct link', l.pc.connectionState);
    if (l.pc.connectionState === 'failed' && !l.began) {
      count('Direct links that failed');
      say('link', unreachable ? "The two devices gave addresses on different networks, so they can't reach each other. This can happen when the GM's phone is the hotspot. Turn off mobile data on it, or use a different phone as the hotspot, and try again."
        : "The two devices didn't find each other. Check that any VPN is off on both, that both allow nearby devices, and that both are on the hotspot. Then try again.", 'bad');
      help(true);
    }
  };
};
document.addEventListener('visibilitychange', () => {
  if (document.visibilityState !== 'visible') return;
  if (links.length) {
    count('Times this page came back to the front while linked');
    if (!lights || lights.released) navigator.wakeLock?.request('screen').then(w => lights = w).catch(() => { });
  }
});
setInterval(() => {
  const now = links.filter(l => l.line.readyState === 'open' && Date.now() - l.last < 8000).length;
  if (now > (Number(log['Most devices linked at once']) || 0)) note('Most devices linked at once', now);
  for (const l of links) {
    if (l.line.readyState === 'open') try { l.line.send('.'); } catch { }
    const quiet = Math.round((Date.now() - l.last) / 1000), lost = quiet > 8 || l.line.readyState !== 'open';
    if (lost && !l.lost) count('Times a link went quiet');
    if (!lost && l.lost) count('Times a quiet link came back by itself');
    l.lost = lost;
    const minutes = Math.floor((l.last - l.began) / 60000);
    l.box.textContent = lost ? `${l.who}: nothing heard for ${quiet} seconds. It had worked for ${minutes} minutes.` : `${l.who}: linked for ${minutes} minutes.`;
    l.box.className = `state ${lost ? 'bad' : 'good'}`;
    if (minutes > (Number(log['Longest link in minutes']) || 0)) note('Longest link in minutes', minutes);
  }
}, 2000);
function step(text, show) {
  const p = document.createElement('p');
  p.textContent = text;
  $('step').replaceChildren(p);
  if (show) code('step', show);
}
function next(text, act) {
  const b = document.createElement('button');
  b.textContent = text;
  b.onclick = act;
  $('step').append(b);
}
async function tryLink(act) {
  $('add').disabled = $('join').disabled = true;
  say('link', '');
  try { await act(); }
  catch (e) { $('step').replaceChildren(); say('link', why(e), 'bad'); note('Last problem with a direct link', e.name); cameraOff(); }
  finally { $('add').disabled = $('join').disabled = false; }
}
let players = 0, open = null;
$('add').onclick = () => tryLink(async () => {
  note('Side of the link', 'GM');
  await camera();
  if (open && !open.began) open.pc.close();
  const l = open = link(`Player ${++players}`);
  waiting(l);
  await l.pc.setLocalDescription(await l.pc.createOffer());
  await gathered(l.pc);
  step('The player taps "Player: join the GM" and scans this code. Their phone then shows a code of its own.', `LOOMGM:${pack(l.pc.localDescription.sdp)}`);
  next("Scan the player's code", () => tryLink(async () => {
    const answer = await scan("Point the camera at the code on the player's screen.", 'LOOMPLAYER:');
    if (!answer) return;
    await l.pc.setRemoteDescription({ type: 'answer', sdp: unpack(answer, 'active') });
    step('Linking the two devices…');
  }));
});
$('join').onclick = () => tryLink(async () => {
  note('Side of the link', 'player');
  const offer = await scan("Point the camera at the code on the GM's screen.", 'LOOMGM:');
  if (!offer) return;
  if (open && !open.began) open.pc.close();
  const l = open = link('the GM');
  waiting(l);
  await l.pc.setRemoteDescription({ type: 'offer', sdp: unpack(offer, 'actpass') });
  await l.pc.setLocalDescription(await l.pc.createAnswer());
  await gathered(l.pc);
  const answer = pack(l.pc.localDescription.sdp);
  compare(theirWays);
  step('Now the GM scans this code. Keep it on the screen until it says "Linked".', `LOOMPLAYER:${answer}`);
});
$('send').onclick = () => {
  const text = `Hello at ${new Date().toLocaleTimeString()}`, to = links.filter(l => l.line.readyState === 'open');
  to.forEach(l => l.line.send(text));
  say('link', to.length ? `Sent to ${to.length === 1 ? to[0].who : `${to.length} devices`}.` : 'No link is open. Link the devices again.', to.length ? 'good' : 'bad');
};

$('stop').onclick = () => scanning = false;
$('camera').oncancel = () => scanning = false;
for (const r of document.querySelectorAll('[name=laptop]')) {
  if (r.value === log["The laptop's page"]) r.checked = true;
  r.onchange = () => note("The laptop's page", r.value);
}
$('copy').onclick = async () => {
  try { await navigator.clipboard.writeText($('results').textContent); $('copy').textContent = 'Copied'; }
  catch { getSelection().selectAllChildren($('results')); $('copy').textContent = 'Selected. Copy it by hand'; }
  setTimeout(() => $('copy').textContent = 'Copy the results', 2500);
};
$('clear').onclick = () => { localStorage.removeItem('loom-trial'); location.reload(); };
start();
