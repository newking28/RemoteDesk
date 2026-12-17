(function () {
  var root = document.documentElement;
  var shown = false;
  function fail(kind) {
    var splash = document.getElementById('splash');
    if (shown || !splash || root.classList.contains('ready')) return;
    shown = true;
    splash.querySelector('p').textContent = {
      old: 'Trình duyệt này quá cũ. Hãy cập nhật iOS hoặc dùng trình duyệt mới hơn.',
      broken: 'Không mở được RemoteDesk. Hãy tải lại trang. Nếu vẫn lỗi, hãy đợi vài phút hoặc cập nhật trình duyệt.',
      network: 'Không mở được RemoteDesk. Hãy kiểm tra mạng rồi tải lại trang.'
    }[kind];
    var button = document.createElement('button');
    button.type = 'button';
    button.className = 'button primary';
    button.textContent = 'Tải lại';
    button.addEventListener('click', function () {
      location.reload();
    });
    splash.appendChild(button);
  }
  window.addEventListener('error', function (event) {
    var target = event.target;
    if (target && target.tagName === 'SCRIPT') fail('network');
    else fail('broken');
  }, true);
  document.addEventListener('DOMContentLoaded', function () {
    if (!('noModule' in document.createElement('script'))) fail('old');
  });
  setTimeout(function () {
    fail('network');
  }, 20000);
})();
