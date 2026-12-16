// Parola alanı yanındaki göz düğmesi: [data-toggle-password="#alanId"]
document.addEventListener('click', function (e) {
  var btn = e.target.closest('[data-toggle-password]');
  if (!btn) return;

  var input = document.querySelector(btn.getAttribute('data-toggle-password'));
  if (!input) return;

  var show = input.type === 'password';
  input.type = show ? 'text' : 'password';

  var label = show ? 'Parolayı gizle' : 'Parolayı göster';
  btn.setAttribute('aria-pressed', show ? 'true' : 'false');
  btn.setAttribute('aria-label', label);
  btn.title = label;

  var use = btn.querySelector('use');
  if (use) use.setAttribute('href', show ? '#i-eye-off' : '#i-eye');

  input.focus();
});
