'use strict';
// Gerätereiter für K3S, FT-2000, IC-7300 und FT-710: Aufbau kommt vom Gateway (state.panel), Werte aus state.x.
function renderRigTab() {
  const r = S.radio, box = $('#p-rig'), tab = $('#tabRig'), P = r.panel; if (!box || !tab) return;
  tab.classList.toggle('hidden', !P); if (P) tab.textContent = P.title;
  if (!P) { if (S.tab === 'rig') { showTab('radio'); S.wantRig = true; } return; }
  if (S.wantRig && S.tab === 'radio') { S.wantRig = false; return showTab('rig'); }
  if (S.tab !== 'rig') return;
  if (FX.busy || (document.activeElement && box.contains(document.activeElement) && document.activeElement.tagName !== 'BUTTON' && document.activeElement.tagName !== 'SUMMARY')) { FX.pend = true; return; }
  if (S.press) { S.pressPend = true; return; }
  const x = r.x || {}, mode = (act() || {}).mode || '', ctl = isCtl(), T = (v) => Array.isArray(v) ? v[LANG === 'de' ? 0 : 1] : v;
  const key = JSON.stringify([x, mode, ctl, LANG, P.title, r.connected]); if (key === S.rigKey && box.children.length) return; S.rigKey = key;
  const GR = { rx: ['Empfang', 'Receive'], fil: ['Filter', 'Filter'], tx: ['Senden', 'Transmit'], cw: ['CW', 'CW'] };
  box.innerHTML = '';
  if (!r.connected) { box.append(h('div', { class: 'muted' }, t('notConnected'))); return; }
  const send = (k) => (v) => radioCmd({ cmd: 'x', key: k, val: v });
  for (const g of ['rx', 'fil', 'tx', 'cw']) {
    const rows = [], at = {};
    for (const it of P.items.filter(i => i.g === g)) {
      const v = x[it.k], off = !ctl || (it.m && !new RegExp(it.m).test(mode)), known = v !== undefined && v !== null, u = it.u || '', f = (n) => (it.sg && n > 0 ? '+' : '') + (it.step < 1 ? n.toFixed(1).replace('.', LANG === 'de' ? ',' : '.') : n) + u;
      let el, btn = null;
      if (it.t === 'note') el = h('div', { class: 'small muted' }, T(it.n));
      else if (it.t === 'tog') btn = fxTog(T(it.l), v, send(it.k));
      else if (it.t === 'btn') { const on = S.st.tx && S.st.tx.kind === 'tune'; btn = h('button', { class: 'btn small tog' + (on ? ' on danger' : ''), onclick: () => send(it.k)(1) }, T(it.n) + (on ? ' ■' : '')); }
      else if (it.t === 'sel') el = fxSel(T(it.n), v, (known ? [] : [{ v: '', l: '–' }]).concat(it.o.map(o => ({ v: o[0], l: T(o[1]) }))), (q) => { document.activeElement && document.activeElement.blur(); if (q !== '') send(it.k)(+q); });
      else if (it.t === 'ro') { el = h('div', { class: 'row' }, h('span', { class: 'lbl' }, T(it.n)), h('span', { class: 'mono small' }, known ? (it.p || '') + f(v) : '–')); if (it.b) el.append(h('button', { class: 'btn small', onclick: () => send(it.k)(1) }, T(it.b))); }
      else {
        el = fxSl(T(it.n), v, it.min, it.max, it.step, send(it.k), f);
        if (it.c) el.append(h('button', { class: 'btn small', onclick: () => send(it.k)(it.c0) }, T(it.c)));
      }
      if (btn) { btn.disabled = off; const host = it.row && at[it.row]; if (host) { host.querySelector('.btnrow').append(btn); continue; } el = fxRow(T(it.n), btn); }
      else if (off) for (const e of el.querySelectorAll('input,select,button')) e.disabled = true;
      if (it.k) at[it.k] = el; rows.push(el);
    }
    box.append(fxSec('rig_' + g, T(GR[g]), ...rows));
  }
}
