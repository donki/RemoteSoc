'use strict';
// Web de gestión de RemoteSoc: lista de equipos, contraseñas, exportación y control desde el navegador.

// Idioma: el elegido en este navegador; si no, el suyo.
const memory = { get: k => { try { return localStorage.getItem('remotesoc-' + k); } catch { return null; } }, set: (k, v) => { try { localStorage.setItem('remotesoc-' + k, v); } catch { } } };
const es = memory.get('language') ? memory.get('language') === 'es' : /^(es|ca|gl|eu)\b/i.test(navigator.language || 'es');
const T = (a, b) => es ? a : b;
const $ = s => document.querySelector(s);
document.documentElement.lang = es ? 'es' : 'en';

const words = {
  login: T('Entrar en la gestión', 'Sign in to manage'), user: T('Usuario', 'User'),
  password: T('Contraseña', 'Password'), enter: T('Entrar', 'Sign in'),
  code: T('Código de 6 cifras', '6-digit code'), again: T('Volver', 'Back'), openapp: T('Abrir en este dispositivo', 'Open on this device'),
  setup: T('Escanea este código con tu aplicación de códigos y escribe el que te enseñe. Desde ahora se pedirá siempre, además de la contraseña.',
    'Scan this code with your authenticator app and type the code it shows. From now on it is always asked for, besides the password.'),
  byhand: T('Si no puedes escanearlo, escribe esta clave a mano. Guárdala: es la única vez que se ve.', 'If you cannot scan it, type this key by hand. Keep it safe: it is only shown now.'), cancel: T('Cancelar', 'Cancel'),
};
for (const e of document.querySelectorAll('[data-t]')) e.textContent = words[e.dataset.t];
const names = {
  refresh: T('Actualizar la lista', 'Refresh the list'), export: T('Exportar contraseñas y datos del servidor', 'Export passwords and server data'), logout: T('Salir', 'Sign out'),
  users: T('Usuarios y mi contraseña', 'Users and my password'), about: T('Acerca de RemoteSoc', 'About RemoteSoc'), cad: 'Ctrl+Alt+Supr', win: T('Tecla Windows', 'Windows key'), keys: T('Teclado', 'Keyboard'), full: T('Pantalla completa', 'Full screen'),
  leave: T('Terminar la sesión', 'End the session'), screen: T('Pantalla', 'Screen'), quality: T('Calidad de la imagen', 'Image quality'), typing: T('Teclado', 'Keyboard'),
};
if (!es) names.cad = 'Ctrl+Alt+Del';
for (const [id, name] of Object.entries(names)) { const e = $('#' + id); e.setAttribute('aria-label', name); if (id !== 'typing') e.title = name; }

function icon(id) {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg'), use = document.createElementNS('http://www.w3.org/2000/svg', 'use');
  use.setAttribute('href', '#i-' + id);
  svg.append(use);
  return svg;
}
function el(tag, cls, ...children) { const e = document.createElement(tag); if (cls) e.className = cls; e.append(...children); return e; }

function button(ic, name, click, cls = 'outline') {
  const b = el('button', cls, icon(ic), el('span', '', name));
  b.type = 'button';
  b.addEventListener('click', click);
  return b;
}

/** Botones de idioma con su bandera; el elegido, relleno. */
function languages() {
  return [['es', 'Español'], ['en', 'English']].map(([code, name]) => {
    const active = (code === 'es') === es;
    const b = button(code, name, () => { if (!active) { memory.set('language', code); location.reload(); } }, active ? 'primary' : 'outline');
    b.firstChild.classList.add('flag');
    b.setAttribute('aria-pressed', active); b.lang = code;
    return b;
  });
}
$('.languages').append(...languages());

// El ojo de las contraseñas.
const eyes = new Map();
for (const box of document.querySelectorAll('.secret')) {
  const field = box.querySelector('input'), eye = el('button', 'icon', icon('eye'));
  const show = visible => {
    field.type = visible ? 'text' : 'password';
    eye.replaceChildren(icon(visible ? 'hide' : 'eye'));
    eye.title = visible ? T('Ocultar la contraseña', 'Hide password') : T('Ver la contraseña', 'Show password');
    eye.setAttribute('aria-label', eye.title);
  };
  eye.type = 'button';
  eye.addEventListener('click', e => { e.preventDefault(); show(field.type === 'password'); field.focus(); });
  box.append(eye);
  eyes.set(field, secret => { eye.hidden = !secret; if (secret) show(false); else field.type = 'text'; });
  eyes.get(field)(true);
}

async function call(path, body) {
  const r = await fetch('/web/' + path, body === undefined ? {} : { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
  if (r.status === 401 && path !== 'login') showLogin();
  return r;
}
const failed = () => T('No se llega al servidor. Comprueba la red.', 'The server cannot be reached. Check the network.');

// --- Entrar y salir ---

function showLogin() {
  $('#devices').hidden = $('#tools').hidden = true;
  $('#who').textContent = '';
  if ($('#login').hidden) { firstStep(); $('#login').hidden = false; $('#login').elements.user.focus(); }
}

function firstStep() {
  const f = $('#login');
  $('#first').hidden = false;
  $('#second').hidden = $('#setup').hidden = true;
  f.elements.code.value = $('#secret').textContent = ''; f.elements.code.required = false;
  $('#openapp').removeAttribute('href');
  $('#qr').width = $('#qr').height = 1;
}
$('#again').addEventListener('click', () => { firstStep(); $('#login .error').textContent = ''; $('#login').elements.password.focus(); });

/** Segundo paso: el código. La primera vez trae además lo que hay que poner en la aplicación de códigos. */
function secondStep(step) {
  $('#first').hidden = true;
  $('#second').hidden = false;
  $('#setup').hidden = !step.secret;
  if (step.secret) {
    const c = $('#qr'), n = step.qr.length, size = 6, ink = c.getContext('2d');
    c.width = c.height = n * size;
    ink.fillStyle = '#fff'; ink.fillRect(0, 0, c.width, c.height);
    ink.fillStyle = '#000';
    step.qr.forEach((row, y) => { for (let x = 0; x < n; x++) if (row[x] === '1') ink.fillRect(x * size, y * size, size, size); });
    c.setAttribute('aria-label', T('Código QR para la aplicación de códigos', 'QR code for the authenticator app'));
    $('#secret').textContent = step.secret.match(/.{1,4}/g).join(' ');
    $('#openapp').href = step.uri;
  }
  const code = $('#login').elements.code;
  code.required = true;
  code.focus();
}

$('#login').addEventListener('submit', async e => {
  e.preventDefault();
  const f = e.target, error = f.querySelector('.error'), button = $('#enter'), second = !$('#second').hidden;
  error.textContent = ''; button.disabled = true;
  try {
    const r = await call('login', { user: f.elements.user.value.trim(), password: f.elements.password.value, code: second ? f.elements.code.value : null });
    if (r.status === 200) { secondStep(await r.json()); button.disabled = false; return; }
    if (r.ok) { f.elements.password.value = ''; eyes.get(f.elements.password)(true); firstStep(); await load(); welcome(); }
    else error.textContent = r.status === 429 ? T('Demasiados intentos. Espera cinco minutos.', 'Too many attempts. Wait five minutes.')
      : r.status === 401 && second ? T('Ese código no vale. Espera al siguiente y comprueba la hora de tu dispositivo.', 'That code is not valid. Wait for the next one and check the time on your device.')
      : r.status === 401 ? T('El usuario o la contraseña no son correctos.', 'Wrong user or password.') : failed();
  } catch { error.textContent = failed(); }
  button.disabled = false;
});
$('#logout').addEventListener('click', async () => { try { await call('logout', {}); } catch { } showLogin(); });

// --- Lista ---

let shown = '', fingerprint = '', known = [], me = {};
async function load() {
  let data;
  try { const r = await call('devices'); if (!r.ok) return; data = await r.json(); }
  catch { if (!$('#devices').hidden) $('#count').textContent = failed(); else showLogin(); return; }
  $('#login').hidden = true;
  $('#devices').hidden = $('#tools').hidden = false;
  $('#who').textContent = `${data.user} · v${data.version}`;
  me = data;
  $('#users').hidden = !data.personal;
  known = data.devices;
  const n = known.length;
  $('#count').textContent = n === 0 ? T('No hay ningún equipo conectado.', 'No computers online.') : n === 1 ? T('1 equipo conectado', '1 computer online') : n + T(' equipos conectados', ' computers online');
  fingerprint = data.fingerprint;
  const now = JSON.stringify(data.devices);
  if (now === shown) return;   // sin cambios no se rehace: se perdería el foco
  shown = now;
  const list = $('#list'), none = T('Sin grupo', 'No group'), groups = new Map();
  for (const d of data.devices.sort((a, b) => a.alias.localeCompare(b.alias))) {
    const g = d.group || none;
    if (!groups.has(g)) groups.set(g, []);
    groups.get(g).push(d);
  }
  list.replaceChildren();
  for (const [g, devices] of [...groups].sort((a, b) => (a[0] === none) - (b[0] === none) || a[0].localeCompare(b[0])))
    list.append(el('h3', '', g), ...devices.map(row));
}

function row(d) {
  const network = d.kind === 'Gateway';
  const name = el('div', 'name', el('b', '', d.alias + (network ? T(' (red del servidor)', ' (server network)') : d.kind === 'Manager' ? T(' (gestor)', ' (manager)') : '')),
    el('span', '', d.address ? `${d.id} · ${d.address}` : d.id));
  const act = (ic, title, click, enabled = true) => {
    const b = el('button', 'icon', icon(ic));
    b.title = title; b.setAttribute('aria-label', `${title}: ${d.alias}`); b.disabled = !enabled;
    b.addEventListener('click', click);
    return b;
  };
  const e = el('div', 'card device', icon(network ? 'net' : 'control'), name);
  if (!network) {
    e.append(act('control', T('Controlar', 'Control'), () => connect(d)));
    e.append(act('key', d.hasPassword ? T('Ver la contraseña de conexión', 'Show the connection password')
      : T('Sin contraseña que enseñar: actualiza RemoteSoc en ese equipo', 'No password to show: update RemoteSoc on that computer'), () => showPassword(d), d.hasPassword));
  }
  e.append(act('group', T('Mover a un grupo', 'Move to a group'), () => move(d)));
  return e;
}

$('#refresh').addEventListener('click', load);
setInterval(() => { if (!document.hidden && !$('#devices').hidden && $('#remote').hidden) load(); }, 5000);

// --- Cuadro de diálogo ---

/** Pregunta y ejecuta accept(valor, marcada, modo, segundo valor); then, ya cerrado. Con modes se elige antes de qué campo se trata: si devuelve un texto, es el error y no se cierra. */
function ask({ title, text = '', field, value = '', secret = false, more, check, checked = false, modes, yes, accept, then, readOnly = false }) {
  const d = $('#ask'), form = d.querySelector('form'), input = d.querySelector('.field input'), box = d.querySelector('.check input'), error = d.querySelector('.error'), mode = d.querySelector('.mode select');
  d.querySelector('h2').textContent = title;
  d.querySelector('.text').textContent = text;
  d.querySelector('.field').hidden = field === undefined;
  d.querySelector('.field span').textContent = field ?? '';
  eyes.get(input)(secret); input.value = value; input.readOnly = readOnly; input.autocomplete = secret ? 'new-password' : 'off';
  const second = d.querySelector('.more input');
  d.querySelector('.more').hidden = more === undefined;
  d.querySelector('.more span').textContent = more ?? '';
  eyes.get(second)(true); second.value = '';
  d.querySelector('.check').hidden = check === undefined;
  d.querySelector('.check span').textContent = check ?? '';
  box.checked = checked;
  d.querySelector('.mode').hidden = !modes;
  d.querySelector('.mode span').textContent = T('Cómo se cifra', 'How it is encrypted');
  mode.replaceChildren(...(modes ?? []).map((m, i) => new Option(m.name, i)));
  mode.onchange = () => {
    const m = modes[mode.selectedIndex];
    d.querySelector('.text').textContent = m.text;
    d.querySelector('.field span').textContent = m.field;
    eyes.get(input)(!!m.secret); input.autocomplete = m.secret ? 'new-password' : 'off'; input.value = ''; error.textContent = '';
  };
  d.querySelector('.yes').textContent = yes;
  error.textContent = '';
  if (modes) { d.querySelector('.field').hidden = false; mode.onchange(); }
  form.onsubmit = async e => {
    e.preventDefault();
    const button = form.querySelector('.primary');
    button.disabled = true;
    let message;
    try { message = await accept(input.value, box.checked, mode.selectedIndex, second.value); } catch { message = failed(); }
    button.disabled = false;
    if (message) error.textContent = message; else d.close();
  };
  d.onclose = () => { input.value = second.value = ''; then?.(); };
  d.showModal();
  if (field !== undefined || modes) { input.focus(); input.select(); }
}
$('#ask .cancel').addEventListener('click', () => $('#ask').close());

async function showPassword(d) {
  let r;
  try { r = await call(`devices/${encodeURIComponent(d.id)}/password`, {}); } catch { $('#count').textContent = failed(); return; }
  if (!r.ok) return;
  ask({ title: d.alias, field: T('Contraseña de conexión', 'Connection password'), value: await r.text(), readOnly: true, yes: T('Copiar', 'Copy'),
    accept: async v => { try { await navigator.clipboard.writeText(v); } catch { return T('El navegador no deja copiar: selecciónala y cópiala a mano.', 'The browser does not allow copying: select it and copy it by hand.'); } } });
}

function move(d) {
  ask({ title: T('Mover a un grupo', 'Move to a group'), field: T(`Grupo para «${d.alias}» (vacío = sin grupo)`, `Group for “${d.alias}” (empty = no group)`), value: d.group, yes: T('Mover', 'Move'),
    accept: async v => { const r = await call(`devices/${encodeURIComponent(d.id)}/group`, { group: v }); if (!r.ok) return T('Ese equipo ya no está conectado.', 'That computer is no longer online.'); load(); } });
}

const exportModes = [
  { name: T('Para un solo dispositivo (con su código)', 'For a single device (with its code)'),
    text: T('Solo ese dispositivo podrá abrir el fichero, y no hay frase que compartir. En él: botón de la llave, «Copiar el código de este dispositivo»; después, el fichero se importa desde el mismo botón.',
      'Only that device will be able to open the file, and there is no passphrase to share. On it: key button, “Copy the code of this device”; the file is then imported from the same button.'),
    field: T('Código del dispositivo (empieza por socpub1:)', 'Code of the device (starts with socpub1:)') },
  { name: T('Con una frase (para varios dispositivos)', 'With a passphrase (for several devices)'),
    text: T('Lo abrirá cualquiera que tenga el fichero y la frase. Se importa con el botón de la llave de RemoteSoc para Windows o Android.',
      'Anyone with the file and the passphrase can open it. It is imported with the key button of RemoteSoc for Windows or Android.'),
    field: T('Frase para cifrarlo (al menos 10 caracteres)', 'Passphrase to encrypt it (at least 10 characters)'), secret: true },
];
$('#export').addEventListener('click', () => ask({
  title: names.export, modes: exportModes, checked: true,
  check: T('Incluir también la dirección, la clave de acceso y la huella del servidor', 'Also include the address, the access key and the fingerprint of the server'), yes: T('Exportar', 'Export'),
  accept: async (value, includeServer, mode) => {
    if (mode === 1 && value.length < 10) return T('La frase tiene que tener al menos 10 caracteres.', 'The passphrase must have at least 10 characters.');
    const badCode = T('Eso no es el código de un dispositivo. Cópialo entero, desde «socpub1:».', 'That is not the code of a device. Copy all of it, from “socpub1:”.');
    if (mode === 0 && !value.trim()) return badCode;
    const r = await call('export', mode === 0 ? { publicKey: value, includeServer } : { passphrase: value, includeServer });
    if (!r.ok) return mode === 0 && r.status === 400 ? badCode : failed();
    const a = el('a');
    a.href = URL.createObjectURL(await r.blob());
    a.download = 'remotesoc.socconf';
    a.click();
    memory.set('exported', 1);
    setTimeout(() => URL.revokeObjectURL(a.href), 10000);
    if (mode === 0) $('#count').textContent = T('Exportado. Si el dispositivo pregunta por la huella del servidor, es: ', 'Exported. If the device asks about the server fingerprint, it is: ') + fingerprint;
  },
}));

// --- Usuarios ---

const tooMany = () => T('Demasiados intentos. Espera cinco minutos.', 'Too many attempts. Wait five minutes.');
const refusal = r => r.status === 409 ? T('Tiene que quedar al menos un administrador que pueda entrar.', 'At least one administrator who can sign in must remain.')
  : r.status === 404 ? T('Ese usuario ya no existe.', 'That user no longer exists.') : r.status === 403 ? T('Ya no eres administrador.', 'You are no longer an administrator.') : failed();

async function users() {
  let data = null;
  if (me.admin) try { const r = await call('users'); if (r.status === 401) return; if (r.ok) data = await r.json(); } catch { }
  const error = el('p', 'error', me.admin && !data ? failed() : '');
  error.setAttribute('role', 'alert');
  const change = async (path, body) => {
    try { const r = await call(path, body); if (r.ok) users(); else error.textContent = refusal(r); } catch { error.textContent = failed(); }
  };
  const content = [error];
  if (data) {
    content.push(el('p', '', T('Cada persona entra en la web y en los programas con su usuario, su contraseña y un código. Todos ven y controlan todos los equipos; los administradores gestionan además los usuarios.',
      'Each person signs in to the web page and the programs with their user, password and a code. Everyone sees and controls all the computers; administrators also manage the users.')));
    content.push(...data.users.map(u => userRow(u, u.name === data.me, change)));
    content.push(el('div', 'choices', button('add', T('Añadir un usuario', 'Add a user'), addUser)));
    const box = el('input'); box.type = 'checkbox'; box.checked = data.sharedAccount;
    box.addEventListener('change', () => change('shared', { allowed: box.checked }));
    content.push(el('h3', '', T('Programas sin actualizar', 'Programs not yet updated')),
      el('label', 'check', box, el('span', '', T('Dejar que entren con la cuenta compartida, sin código. Quítalo cuando todos los programas pidan usuario.',
        'Let them in with the shared account, without a code. Turn it off once every program asks for a user.'))));
  }
  let trusted = null;
  try { const r = await call('trusted'); if (r.ok) trusted = await r.json(); } catch { }
  content.push(el('h3', '', T('Dispositivos de confianza', 'Trusted devices')), el('p', '', trusted === null ? failed() : trusted.length
    ? T('Los programas donde ya se ha entrado. No vuelven a pedir la contraseña hasta que se les quita la confianza.', 'The programs already signed in. They do not ask for the password again until you remove them.')
    : T('Ninguno: aún no se ha entrado desde un programa.', 'None: nobody has signed in from a program yet.')), ...(trusted ?? []).map(deviceRow));
  content.push(el('h3', '', T('Mi cuenta', 'My account') + ` · ${me.user}`), el('div', 'choices', button('key', T('Cambiar mi contraseña', 'Change my password'), ownPassword)));
  panel(data ? T('Usuarios', 'Users') : T('Mi cuenta', 'My account'), content, closePanel());
}
$('#users').addEventListener('click', users);

function deviceRow(d) {
  const name = d.device || T('Dispositivo sin nombre', 'Unnamed device');
  const b = el('button', 'icon', icon('trash')), title = T('Quitar la confianza', 'Remove');
  b.type = 'button'; b.title = title; b.setAttribute('aria-label', `${title}: ${name}`);
  b.addEventListener('click', () => ask({ title: T('Quitar la confianza', 'Remove device'), yes: title, then: users,
    text: T(`«${name}» tendrá que volver a entrar con usuario, contraseña y código.`, `“${name}” will have to sign in again with user, password and code.`),
    accept: async () => { const r = await call(`trusted/${d.id}/delete`, {}); if (!r.ok && r.status !== 404) return refusal(r); } }));
  const used = new Date(d.used).toLocaleDateString(es ? 'es' : 'en', { day: 'numeric', month: 'long', year: 'numeric' });
  return el('div', 'card user', el('div', 'name', el('b', '', name), el('span', '', [d.user, d.address, T('último uso: ', 'last used: ') + used].filter(Boolean).join(' · '))), el('div', 'acts', b));
}

function userRow(u, mine, change) {
  const state = [u.isAdmin ? T('Administrador', 'Administrator') : T('Usuario', 'User')];
  if (mine) state.push(T('tú', 'you'));
  if (!u.enabled) state.push(T('desactivado', 'disabled')); else if (!u.hasCode) state.push(T('aún no ha puesto el código', 'has not set up the code yet'));
  const path = `users/${encodeURIComponent(u.name)}/`;
  const act = (ic, title, click, pressed) => {
    const b = el('button', 'icon', icon(ic));
    b.type = 'button'; b.title = title; b.setAttribute('aria-label', `${title}: ${u.name}`);
    if (pressed !== undefined) b.setAttribute('aria-pressed', pressed);
    b.addEventListener('click', click);
    return b;
  };
  const e = el('div', 'card user', el('div', 'name', el('b', '', u.name), el('span', '', state.join(' · '))));
  // Lo de uno mismo, no: se quedaría fuera de donde está.
  if (!mine) e.append(el('div', 'acts',
    act('key', T('Contraseña nueva', 'New password'), () => renew(u, path)),
    act('shield', u.isAdmin ? T('Quitar de administradores', 'Remove from administrators') : T('Hacer administrador', 'Make administrator'), () => change(path + 'access', { admin: !u.isAdmin, enabled: u.enabled }), u.isAdmin),
    act('stop', u.enabled ? T('Desactivar', 'Disable') : T('Activar', 'Enable'), () => change(path + 'access', { admin: u.isAdmin, enabled: !u.enabled }), !u.enabled),
    act('trash', T('Borrar', 'Delete'), () => ask({ title: T('Borrar usuario', 'Delete user'), text: T(`«${u.name}» dejará de poder entrar y se cerrarán sus sesiones.`, `“${u.name}” will no longer be able to sign in and their sessions will be closed.`),
      yes: T('Borrar', 'Delete'), accept: async () => { const r = await call(path + 'delete', {}); if (!r.ok) return refusal(r); }, then: users }))));
  return e;
}

/** La contraseña que ha dado el servidor: no se puede volver a ver. */
function giveSecret(name, password) {
  ask({ title: T(`Contraseña de «${name}»`, `Password of “${name}”`), field: T('Contraseña', 'Password'), value: password, readOnly: true, yes: T('Copiar', 'Copy'),
    text: T('Cópiala y dásela ahora: no se vuelve a enseñar. La primera vez que entre pondrá su aplicación de códigos, así que conviene que lo haga enseguida.',
      'Copy it and hand it over now: it is not shown again. The first time they sign in they set up their authenticator app, so they should do it soon.'),
    accept: async v => { try { await navigator.clipboard.writeText(v); } catch { return T('El navegador no deja copiar: selecciónala y cópiala a mano.', 'The browser does not allow copying: select it and copy it by hand.'); } }, then: users });
}

function addUser() {
  let given;
  ask({ title: T('Añadir un usuario', 'Add a user'), field: T('Nombre (letras, cifras y . _ - @)', 'Name (letters, digits and . _ - @)'), check: T('Administrador: puede gestionar los usuarios', 'Administrator: can manage the users'), yes: T('Añadir', 'Add'),
    accept: async (name, admin) => {
      const r = await call('users', { name, admin });
      if (r.status === 400) return T('Ese nombre no vale: de 1 a 32 letras, cifras o . _ - @, sin espacios.', 'That name is not valid: 1 to 32 letters, digits or . _ - @, without spaces.');
      if (r.status === 409) return T('Ya hay un usuario con ese nombre.', 'There is already a user with that name.');
      if (!r.ok) return refusal(r);
      given = [name.trim(), await r.text()];
    }, then: () => { if (given) giveSecret(...given); } });
}

function renew(u, path) {
  let given;
  ask({ title: T('Contraseña nueva', 'New password'), text: T(`La contraseña y el código de «${u.name}» dejarán de valer y se cerrarán sus sesiones. Tendrá que volver a poner su aplicación de códigos.`,
    `The password and the code of “${u.name}” will stop working and their sessions will be closed. They will have to set up their authenticator app again.`), yes: T('Crear', 'Create'),
    accept: async () => { const r = await call(path + 'password', {}); if (!r.ok) return refusal(r); given = await r.text(); }, then: () => { if (given) giveSecret(u.name, given); } });
}

function ownPassword() {
  ask({ title: T('Cambiar mi contraseña', 'Change my password'), text: T('El código sigue siendo el mismo. Se cerrarán tus otras sesiones, también las de los programas.', 'The code stays the same. Your other sessions will be closed, including those of the programs.'),
    field: T('Contraseña actual', 'Current password'), secret: true, more: T('Contraseña nueva (al menos 12 caracteres)', 'New password (at least 12 characters)'), yes: T('Cambiar', 'Change'),
    accept: async (current, _, __, password) => {
      if (password.length < 12) return T('La contraseña nueva tiene que tener al menos 12 caracteres.', 'The new password must have at least 12 characters.');
      const r = await call('me/password', { current, password });
      if (!r.ok) return r.status === 403 ? T('La contraseña actual no es correcta.', 'The current password is not correct.') : r.status === 429 ? tooMany() : failed();
    } });
}

// --- Acerca de, novedades y guía ---

function panel(title, content, ...buttons) {
  const d = $('#info');
  d.querySelector('h2').textContent = title;
  d.querySelector('.content').replaceChildren(...content);
  d.querySelector('.content').scrollTop = 0;
  d.querySelector('.buttons').replaceChildren(...buttons);
  if (!d.open) d.showModal();
}
const closePanel = () => button('ok', T('Cerrar', 'Close'), () => $('#info').close(), 'primary');
const section = (title, lines, item) => [el('h3', '', title), ...(item ? [el('ul', '', ...lines.map(l => el('li', '', l)))] : lines.map(l => el('p', '', l)))];

let texts = null;
async function readTexts() {
  if (!texts) { const r = await call('texts/' + (es ? 'es' : 'en')); if (r.ok) texts = await r.json(); }
  return texts;
}

async function about() {
  try { if (!await readTexts()) return; } catch { $('#count').textContent = failed(); return; }
  const card = (cls, title, ...content) => el('section', 'card about ' + cls, ...(title ? [el('h3', '', title)] : []), ...content);
  const link = (text, url) => { const a = el('a', '', text); a.href = url; if (url.startsWith('http')) { a.target = '_blank'; a.rel = 'noopener'; } return a; };
  const hint = text => el('p', 'hint', text), lines = all => all.map(l => el('p', '', l));
  const logo = el('img'); logo.src = '/web/icon.png'; logo.alt = ''; logo.width = logo.height = 84;
  const [privacy, license, legal] = texts.legal;
  panel(names.about, [
    card('head', '', logo, el('b', '', 'RemoteSoc'), el('span', '', 'v' + texts.version), hint(T('Control remoto de tus equipos con tu propio servidor.', 'Remote control of your computers with your own server.')), hint('Socratic')),
    card('', T('Novedades', "What's new"), button('news', T('Ver las novedades', "See what's new"), news)),
    card('center', T('Contacto', 'Contact'), link(T('Escribir al autor', 'Write to the author'), 'mailto:' + texts.contact), hint(T('Sugerencias, fallos o ideas: todo se lee.', 'Suggestions, bugs and ideas: all of it gets read.'))),
    card('center', T('También disponible en', 'Also available on'), link(T('Todas las versiones en GitHub (APK y EXE)', 'All versions on GitHub (APK and EXE)'), texts.source + '/releases'), hint(T('Entra con el mismo usuario en el móvil y en el PC.', 'Sign in with the same user on the phone and on the PC.'))),
    card('center', T('Idioma', 'Language'), el('div', 'pair', ...languages()), hint(T('El idioma se aplica al momento.', 'The language applies right away.'))),
    card('good', privacy.title, ...lines(privacy.lines)),
    card('', license.title, ...lines(license.lines.slice(0, -1)), hint(license.lines.at(-1))),
    card('legal', legal.title, el('div', 'notice', ...lines(legal.lines.slice(0, -1)), el('strong', '', legal.lines.at(-1)))),
  ], closePanel());
}
$('#about').addEventListener('click', about);

async function news() {
  try { if (!await readTexts()) return; } catch { return; }
  memory.set('seen', texts.version);
  panel(T('Novedades de RemoteSoc', "What's new in RemoteSoc"), texts.news.flatMap(s => section('v' + s.title, s.lines, true)), button('guide', T('Guía', 'Guide'), () => guide(0)), closePanel());
}

const steps = [
  { title: T('Pon RemoteSoc en un equipo', 'Put RemoteSoc on a computer'),
    text: T('Instálalo en cada equipo que quieras controlar y pon en sus Ajustes la dirección de este servidor y la clave de acceso. Al conectarse aparece en la lista.',
      'Install it on each computer you want to control, and enter the address of this server and the access key in its Settings. Once connected, it shows up in the list.'),
    done: () => known.length > 0, button: ['download', T('Descargar RemoteSoc', 'Download RemoteSoc'), () => open(texts.source + '/releases/latest', '_blank', 'noopener')] },
  { title: T('Controla un equipo desde aquí', 'Control a computer from here'),
    text: T('El botón de la pantalla abre el escritorio de ese equipo en el navegador, con teclado, ratón y portapapeles.', 'The screen button opens the desktop of that computer in the browser, with keyboard, mouse and clipboard.'),
    done: () => memory.get('controlled'), button: ['control', T('Ir a la lista', 'Go to the list'), () => $('#info').close()] },
  { title: T('Lleva las contraseñas a tus programas', 'Take the passwords to your programs'), optional: true,
    text: T('Exporta las contraseñas de los equipos cifradas para un solo dispositivo y ábrelas en RemoteSoc para Windows o Android.', 'Export the passwords of the computers encrypted for a single device and open them in RemoteSoc for Windows or Android.'),
    done: () => memory.get('exported'), button: ['download', T('Exportar', 'Export'), () => { $('#info').close(); $('#export').click(); }] },
  { title: T('Ordena los equipos en grupos', 'Sort the computers into groups'), optional: true,
    text: T('El botón de la carpeta de cada equipo lo mueve a un grupo.', 'The folder button of each computer moves it to a group.'),
    done: () => known.some(d => d.group), button: ['group', T('Ir a la lista', 'Go to the list'), () => $('#info').close()] },
];
let step = -1;
async function guide(i) {
  try { if (!await readTexts()) return; } catch { return; }
  memory.set('guide', 1);
  step = i;
  const s = steps[i], done = s.done();
  panel(T('Guía', 'Guide') + ` · ${i + 1}/${steps.length}`, [
    el('h3', '', s.title), el('p', 'state' + (done ? ' done' : ''), done ? T('Hecho', 'Done') : s.optional ? T('Opcional', 'Optional') : T('Pendiente', 'Pending')),
    el('p', '', s.text), el('div', 'choices', button(...s.button))],
    ...(i ? [button('back', T('Anterior', 'Back'), () => guide(i - 1))] : []),
    i < steps.length - 1 ? button('next', T('Siguiente', 'Next'), () => guide(i + 1), 'primary') : closePanel());
}
$('#info').addEventListener('close', () => { step = -1; });
// Al volver de otra pestaña se comprueba otra vez cómo está el paso.
document.addEventListener('visibilitychange', async () => { if (!document.hidden && step >= 0) { await load(); if (step >= 0) guide(step); } });

/** La primera vez, la guía; tras una versión nueva, las novedades. */
async function welcome() {
  if ($('#devices').hidden) return;
  try { if (!await readTexts()) return; } catch { return; }
  if (!memory.get('guide')) { memory.set('seen', texts.version); guide(0); }
  else if (memory.get('seen') !== texts.version) news();
}

// --- Control remoto ---

const M = { VideoConfig: 1, VideoFrame: 2, Input: 3, Clipboard: 4, MonitorInfo: 8, SelectMonitor: 9, SetQuality: 10, VideoPatch: 12, FrameEnd: 13, FrameAck: 14, Ping: 15, Pong: 16, TextFocus: 24 };
const canvas = $('#canvas'), g = canvas.getContext('2d', { alpha: false }), typing = $('#typing');
let ws = null, closing = false, gotImage = false, pingTimer = 0;

for (const [q, name] of [[90, T('Alta', 'High')], [70, T('Media', 'Medium')], [50, T('Baja', 'Low')], [30, T('Mínima', 'Minimum')]]) $('#quality').append(new Option(name, q));
const state = text => { $('#rstate').textContent = text; };

function send(type, ...ints) {
  if (ws?.readyState !== WebSocket.OPEN) return;
  const b = new DataView(new ArrayBuffer(1 + ints.length * 4));
  b.setUint8(0, type);
  ints.forEach((v, i) => b.setInt32(1 + i * 4, v));
  ws.send(b.buffer);
}
const input = (kind, x, y, code, down, wheel) => send(M.Input, kind, x, y, code, down, wheel);
const key = (code, down) => input(2, 0, 0, code, down ? 1 : 0, 0);

function connect(d) {
  closing = gotImage = false;
  canvas.width = 16; canvas.height = 9;
  $('#rname').textContent = d.alias;
  $('#remote').hidden = false;
  $('#screen').hidden = true;
  $('#quality').value = 70;
  state(T('Esperando al equipo…', 'Waiting for the computer…'));
  const socket = ws = new WebSocket(`wss://${location.host}/web/remote/${encodeURIComponent(d.id)}`);
  socket.binaryType = 'arraybuffer';
  let queue = Promise.resolve();   // las imágenes se pintan en el orden en que llegan
  socket.onmessage = e => { queue = queue.then(() => ws === socket ? receive(new DataView(e.data)) : 0).catch(() => { }); };
  socket.onclose = () => {
    if (ws !== socket) return;
    ws = null;
    clearInterval(pingTimer);
    if (!closing) queue.then(() => state(gotImage ? T('La sesión ha terminado.', 'The session has ended.')
      : T('Sin imagen: no lo han aceptado allí o no hay sesión iniciada.', 'No image: it was not accepted there or nobody is signed in.')));
  };
  pingTimer = setInterval(() => {
    if (ws?.readyState !== WebSocket.OPEN) return;
    const b = new DataView(new ArrayBuffer(9)); b.setUint8(0, M.Ping); b.setFloat64(1, performance.now()); ws.send(b.buffer);
  }, 1000);
  resetTyping();
  if (!touch) typing.focus();
}

async function receive(v) {
  const body = new Uint8Array(v.buffer, 1);
  switch (v.getUint8(0)) {
    case M.VideoFrame: {
      const img = await createImageBitmap(new Blob([body.subarray(9)], { type: 'image/jpeg' }));
      if (canvas.width !== img.width || canvas.height !== img.height) { canvas.width = img.width; canvas.height = img.height; }
      g.drawImage(img, 0, 0); img.close();
      if (!gotImage) { gotImage = true; memory.set('controlled', 1); state(''); }
      break;
    }
    case M.VideoPatch: {
      const img = await createImageBitmap(new Blob([body.subarray(16)], { type: 'image/jpeg' }));
      g.drawImage(img, v.getInt32(1), v.getInt32(5)); img.close();
      break;
    }
    case M.FrameEnd: send(M.FrameAck, v.getInt32(1)); break;
    case M.Pong: if (gotImage) state(`${Math.round(performance.now() - v.getFloat64(1))} ms`); break;
    case M.MonitorInfo: {
      const n = v.getInt32(1), s = $('#screen');
      s.replaceChildren(...Array.from({ length: n }, (_, i) => new Option(T('Pantalla ', 'Screen ') + (i + 1), i)));
      s.value = v.getInt32(5); s.hidden = n < 2;
      break;
    }
    case M.Clipboard: navigator.clipboard?.writeText(new TextDecoder().decode(body)).catch(() => { }); break;
    case M.TextFocus: if (touch) { if (body[0]) typing.focus(); else typing.blur(); } break;
  }
}

function leave() {
  closing = true;
  releaseKeys();
  ws?.close();
  ws = null;
  clearInterval(pingTimer);
  if (document.fullscreenElement) document.exitFullscreen();
  $('#remote').hidden = true;
  load();
}
$('#leave').addEventListener('click', leave);
addEventListener('pagehide', () => ws?.close());

const refocus = () => { if (!touch) typing.focus(); };
$('#screen').addEventListener('change', e => { send(M.SelectMonitor, +e.target.value); refocus(); });
$('#quality').addEventListener('change', e => {
  const b = new DataView(new ArrayBuffer(6)); b.setUint8(0, M.SetQuality); b.setInt32(1, +e.target.value);
  if (ws?.readyState === WebSocket.OPEN) ws.send(b.buffer);
  refocus();
});
$('#cad').addEventListener('click', () => { key(17, 1); key(18, 1); key(46, 1); key(46, 0); key(18, 0); key(17, 0); refocus(); });
$('#win').addEventListener('click', () => { key(91, 1); key(91, 0); refocus(); });
$('#keys').addEventListener('click', () => typing.focus());
$('#full').addEventListener('click', async () => {
  if (document.fullscreenElement) await document.exitFullscreen();
  else { await $('#remote').requestFullscreen(); navigator.keyboard?.lock?.().catch(() => { }); }   // así Alt+Tab o Esc también van al equipo
  refocus();
});

// Ratón y dedo.
const touch = matchMedia('(pointer: coarse)').matches;
let pending = null;
function at(e) {
  const r = canvas.getBoundingClientRect(), f = (v, size) => Math.max(0, Math.min(65535, Math.round(v * 65535 / Math.max(1, size))));
  return [f(e.clientX - r.left, r.width), f(e.clientY - r.top, r.height)];
}
function moveTo(p) { pending = null; input(0, p[0], p[1], 0, 0, 0); }
function click(code) { input(1, 0, 0, code, 1, 0); input(1, 0, 0, code, 0, 0); }
const buttons = { 0: 0, 2: 1, 1: 2 };

canvas.addEventListener('pointermove', e => {
  if (e.pointerType === 'touch') return;
  const first = pending === null;
  pending = at(e);
  if (first) requestAnimationFrame(() => { if (pending) moveTo(pending); });   // uno por fotograma basta
});
for (const type of ['pointerdown', 'pointerup']) canvas.addEventListener(type, e => {
  if (e.pointerType === 'touch' || !(e.button in buttons)) return;
  e.preventDefault();
  if (type === 'pointerdown') { canvas.setPointerCapture(e.pointerId); typing.focus(); }
  moveTo(at(e));
  input(1, 0, 0, buttons[e.button], type === 'pointerdown' ? 1 : 0, 0);
});
canvas.addEventListener('contextmenu', e => e.preventDefault());
let wheel = 0;
canvas.addEventListener('wheel', e => {
  e.preventDefault();
  wheel -= e.deltaMode === 0 ? e.deltaY * 1.2 : e.deltaY * 40;
  const steps = Math.trunc(wheel / 120) * 120;
  if (steps) { input(3, 0, 0, 0, 0, steps); wheel -= steps; }
}, { passive: false });

// Un toque, clic; mantener, clic derecho; dos dedos, desplazar.
let tap = null;
canvas.addEventListener('touchstart', e => {
  e.preventDefault();
  clearTimeout(tap?.timer);
  const p = e.touches[0];
  tap = { p, y: p.clientY, x: p.clientX, two: e.touches.length > 1, done: false };
  if (tap.two) return;
  const mine = tap;
  tap.timer = setTimeout(() => { mine.done = true; moveTo(at(p)); click(1); }, 550);
}, { passive: false });
canvas.addEventListener('touchmove', e => {
  e.preventDefault();
  if (!tap) return;
  const p = e.touches[0];
  if (tap.two) { const steps = Math.trunc((p.clientY - tap.y) / 30); if (steps) { input(3, 0, 0, 0, 0, steps * 120); tap.y += steps * 30; } }
  else if (Math.hypot(p.clientX - tap.x, p.clientY - tap.y) > 10) { clearTimeout(tap.timer); tap.done = true; moveTo(at(p)); }
}, { passive: false });
canvas.addEventListener('touchend', e => {
  e.preventDefault();
  if (!tap || e.touches.length) return;
  clearTimeout(tap.timer);
  if (!tap.two && !tap.done) { moveTo(at(tap.p)); click(0); }
  tap = null;
}, { passive: false });

// Teclado: lo que se escribe viaja como texto (vale con cualquier distribución); lo demás, como teclas.
const mark = '\u200b';   // siempre hay algo que borrar: así un teclado de pantalla avisa del retroceso
const held = new Set();
let composing = false;
function resetTyping() { typing.value = mark; typing.setSelectionRange(1, 1); }
function releaseKeys() { for (const c of held) key(c, 0); held.clear(); }
function text(s) {
  for (let i = 0; i < s.length; i++) {
    if (s[i] === '\n') { key(13, 1); key(13, 0); } else input(4, 0, 0, s.charCodeAt(i), 1, 0);
  }
}

typing.addEventListener('keydown', e => {
  if (e.isComposing || e.keyCode === 229 || e.key === 'Dead') return;
  // AltGr llega como Ctrl+Alt: se suelta el Ctrl y el carácter que salga va como texto.
  if (e.key === 'AltGraph') { if (held.delete(17)) key(17, 0); return; }
  const altGr = e.getModifierState('AltGraph');
  if (e.key.length === 1 && (altGr || !(e.ctrlKey || e.altKey || e.metaKey))) return;   // lo recoge «input»
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'v') return;                  // lo recoge «paste»
  e.preventDefault();
  if (e.key === 'F11') { $('#full').click(); return; }
  held.add(e.keyCode);
  key(e.keyCode, 1);
});
typing.addEventListener('keyup', e => { if (held.delete(e.keyCode)) { e.preventDefault(); key(e.keyCode, 0); } });
typing.addEventListener('compositionstart', () => { composing = true; });
typing.addEventListener('compositionend', () => { composing = false; typed(); });
typing.addEventListener('input', () => { if (!composing) typed(); });
function typed() {
  const v = typing.value;
  if (!v.includes(mark)) { key(8, 1); key(8, 0); }
  text(v.replaceAll(mark, ''));
  resetTyping();
}
typing.addEventListener('paste', e => {
  e.preventDefault();
  const s = e.clipboardData.getData('text/plain');
  if (s && ws?.readyState === WebSocket.OPEN) {
    const data = new TextEncoder().encode(s), b = new Uint8Array(1 + data.length);
    b[0] = M.Clipboard; b.set(data, 1);
    ws.send(b);
  }
  const hadCtrl = held.has(17);
  setTimeout(() => { if (!hadCtrl) key(17, 1); key(86, 1); key(86, 0); if (!held.has(17)) key(17, 0); }, 150);   // que dé tiempo a llegar el portapapeles
});
typing.addEventListener('blur', releaseKeys);
document.addEventListener('visibilitychange', () => { if (document.hidden) releaseKeys(); });

load().then(() => { if ($('#devices').hidden) showLogin(); else welcome(); });
