// Yetkili bildirim sistemi: çan simgesi, okunmamış rozeti, açılır liste, anlık "toast", ses ve masaüstü bildirimi.
// Sunucuyu düzenli aralıkla yoklar (SignalR gerektirmez). Tüm metinler textContent ile yazılır (XSS güvenli).
(function () {
  'use strict';

  var root = document.getElementById('fpNotif');
  if (!root) return;

  var POLL_MS = 20000;
  var cfg = {
    summary: root.dataset.summaryUrl,
    read: root.dataset.readUrl,
    readAll: root.dataset.readAllUrl,
    details: root.dataset.detailsBase
  };
  var uid = root.dataset.userKey || 'u';
  var KEY_LAST = 'fp.notif.last.' + uid;
  var KEY_SOUND = 'fp.notif.sound.' + uid;

  var badge = document.getElementById('fpNotifBadge');
  var list = document.getElementById('fpNotifList');
  var toastBox = document.getElementById('fpToasts');
  var soundToggle = document.getElementById('fpNotifSound');
  var deskBtn = document.getElementById('fpNotifDesktop');
  var readAllBtn = document.getElementById('fpNotifReadAll');
  var tokenInput = root.querySelector('input[name="__RequestVerificationToken"]');

  function lsGet(k) { try { return window.localStorage.getItem(k); } catch (e) { return null; } }
  function lsSet(k, v) { try { window.localStorage.setItem(k, v); } catch (e) { /* yoksay */ } }

  function token() { return tokenInput ? tokenInput.value : ''; }

  function post(url, params) {
    var body = new URLSearchParams(params || {});
    body.set('__RequestVerificationToken', token());
    return fetch(url, {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
      body: body
    });
  }

  function timeAgo(iso) {
    var t = new Date(iso).getTime();
    if (isNaN(t)) return '';
    var s = Math.max(0, Math.round((Date.now() - t) / 1000));
    if (s < 60) return 'az önce';
    if (s < 3600) return Math.floor(s / 60) + ' dk önce';
    if (s < 86400) return Math.floor(s / 3600) + ' sa önce';
    return new Date(t).toLocaleString('tr-TR', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
  }

  function isCritical(n) { return n.type === 'CriticalRisk'; }

  function open(n) {
    var go = function () { if (n.reportId) window.location.href = cfg.details + '/' + n.reportId; };
    post(cfg.read, { id: n.id }).then(go, go);
  }

  // ---------- Liste ve rozet ----------
  function renderBadge(count) {
    if (!badge) return;
    if (count > 0) {
      badge.textContent = count > 99 ? '99+' : String(count);
      badge.classList.remove('d-none');
    } else {
      badge.classList.add('d-none');
    }
  }

  function renderList(items) {
    if (!list) return;
    list.textContent = '';

    if (!items.length) {
      var empty = document.createElement('div');
      empty.className = 'p-3 text-muted small';
      empty.textContent = 'Henüz bildirim yok.';
      list.appendChild(empty);
      return;
    }

    items.forEach(function (n) {
      var el = document.createElement('button');
      el.type = 'button';
      el.className = 'notif-item' + (n.isRead ? '' : ' unread') + (isCritical(n) ? ' critical' : '');

      var dot = document.createElement('span');
      dot.className = 'notif-dot';

      var body = document.createElement('div');
      var title = document.createElement('div');
      title.className = 'notif-title';
      if (isCritical(n) && !n.isRead) {
        var blink = document.createElement('span');
        blink.className = 'urgent-blink';
        blink.textContent = n.title;
        title.appendChild(blink);
      } else {
        title.textContent = n.title;
      }
      var msg = document.createElement('div');
      msg.className = 'notif-msg';
      msg.textContent = n.message;
      var time = document.createElement('div');
      time.className = 'notif-time';
      time.textContent = timeAgo(n.createdAtUtc);

      body.appendChild(title);
      body.appendChild(msg);
      body.appendChild(time);
      el.appendChild(dot);
      el.appendChild(body);
      el.addEventListener('click', function () { open(n); });
      list.appendChild(el);
    });
  }

  // ---------- Toast, ses, masaüstü bildirimi ----------
  var audioCtx = null;
  function beep(critical) {
    if (lsGet(KEY_SOUND) === '0') return;
    try {
      var Ctx = window.AudioContext || window.webkitAudioContext;
      if (!Ctx) return;
      audioCtx = audioCtx || new Ctx();
      var o = audioCtx.createOscillator();
      var g = audioCtx.createGain();
      o.type = 'sine';
      o.frequency.value = critical ? 880 : 660;
      g.gain.value = 0.06;
      o.connect(g);
      g.connect(audioCtx.destination);
      o.start();
      o.stop(audioCtx.currentTime + (critical ? 0.35 : 0.18));
    } catch (e) { /* tarayıcı sese izin vermedi; yoksay */ }
  }

  function showToast(n) {
    if (!toastBox || typeof bootstrap === 'undefined') return;

    var el = document.createElement('div');
    el.className = 'toast fp-toast' + (isCritical(n) ? ' fp-toast-critical' : '');
    el.setAttribute('role', 'alert');
    el.setAttribute('aria-live', 'assertive');
    el.setAttribute('aria-atomic', 'true');

    var body = document.createElement('div');
    body.className = 'toast-body';

    var title = document.createElement('div');
    title.className = 'notif-title';
    if (isCritical(n)) {
      var blink = document.createElement('span');
      blink.className = 'urgent-blink';
      blink.textContent = n.title;
      title.appendChild(blink);
    } else {
      title.textContent = n.title;
    }
    var msg = document.createElement('div');
    msg.className = 'notif-msg';
    msg.textContent = n.message;
    var hint = document.createElement('div');
    hint.className = 'notif-time';
    hint.textContent = 'Açmak için tıklayın';

    body.appendChild(title);
    body.appendChild(msg);
    body.appendChild(hint);
    el.appendChild(body);
    el.addEventListener('click', function () { open(n); });

    toastBox.appendChild(el);
    var t = new bootstrap.Toast(el, { autohide: !isCritical(n), delay: 9000 });
    el.addEventListener('hidden.bs.toast', function () { el.remove(); });
    t.show();
  }

  function desktop(n) {
    if (!('Notification' in window) || Notification.permission !== 'granted') return;
    try {
      var x = new Notification(n.title, { body: n.message, tag: 'fp-' + n.id, requireInteraction: isCritical(n) });
      x.onclick = function () { window.focus(); open(n); x.close(); };
    } catch (e) { /* yoksay */ }
  }

  function handleNew(data) {
    var last = lsGet(KEY_LAST);
    // İlk ziyarette eski bildirimleri toast olarak yağdırma; yalnızca sonrasında gelenleri göster.
    if (last === null) { lsSet(KEY_LAST, String(data.maxId || 0)); return; }

    var lastId = parseInt(last, 10) || 0;
    var fresh = data.items.filter(function (n) { return n.id > lastId && !n.isRead; }).reverse();
    if (data.maxId > lastId) lsSet(KEY_LAST, String(data.maxId));
    if (!fresh.length) return;

    var anyCritical = fresh.some(isCritical);
    beep(anyCritical);

    fresh.slice(0, 3).forEach(function (n) {
      if (document.hidden) desktop(n); else showToast(n);
    });
    if (fresh.length > 3) {
      showToast({ id: 0, type: 'NewReport', title: 'Yeni bildirimler', message: 'Ve ' + (fresh.length - 3) + ' bildirim daha geldi.', reportId: null });
    }
  }

  // ---------- Yoklama ----------
  function poll() {
    return fetch(cfg.summary, { credentials: 'same-origin', headers: { 'Accept': 'application/json' } })
      .then(function (r) { if (!r.ok) throw new Error('http ' + r.status); return r.json(); })
      .then(function (data) {
        renderBadge(data.unreadCount);
        renderList(data.items);
        handleNew(data);
      })
      .catch(function () { /* geçici hata; bir sonraki yoklamada yeniden denenir */ });
  }

  // ---------- Kontroller ----------
  if (readAllBtn) {
    readAllBtn.addEventListener('click', function (e) {
      e.preventDefault();
      e.stopPropagation();
      post(cfg.readAll).then(poll);
    });
  }

  if (soundToggle) {
    soundToggle.checked = lsGet(KEY_SOUND) !== '0';
    soundToggle.addEventListener('change', function () { lsSet(KEY_SOUND, soundToggle.checked ? '1' : '0'); });
  }

  function refreshDesktopButton() {
    if (!deskBtn) return;
    if (!('Notification' in window)) { deskBtn.classList.add('d-none'); return; }
    if (Notification.permission === 'granted') {
      deskBtn.textContent = 'Masaüstü bildirimleri açık';
      deskBtn.disabled = true;
    } else if (Notification.permission === 'denied') {
      deskBtn.textContent = 'Masaüstü bildirimi tarayıcıdan engellenmiş';
      deskBtn.disabled = true;
    } else {
      deskBtn.textContent = 'Masaüstü bildirimlerini aç';
      deskBtn.disabled = false;
    }
  }
  if (deskBtn) {
    deskBtn.addEventListener('click', function (e) {
      e.preventDefault();
      e.stopPropagation();
      Notification.requestPermission().then(refreshDesktopButton);
    });
    refreshDesktopButton();
  }

  poll();
  window.setInterval(poll, POLL_MS);
  document.addEventListener('visibilitychange', function () { if (!document.hidden) poll(); });
})();
