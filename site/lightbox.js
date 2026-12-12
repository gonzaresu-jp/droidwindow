// 画像タップ時の拡大表示。koinoyamai.love のメディア表示と同じ挙動:
// 全画面オーバーレイ（暗い半透明＋ぼかし）、×・背景タップ・Esc で閉じる。
// 画像のシングルタップでは閉じず、ダブルタップ／ダブルクリックで拡大⇔フィット、
// 拡大中はドラッグでパンできる。前後移動はない。
(function () {
  var targets = document.querySelectorAll('.shot img, .gallery img');
  if (!targets.length) return;

  var box = document.createElement('div');
  box.className = 'lightbox';
  box.setAttribute('role', 'dialog');
  box.setAttribute('aria-modal', 'true');
  var img = document.createElement('img');
  img.alt = '';
  var closeBtn = document.createElement('button');
  closeBtn.className = 'close';
  closeBtn.type = 'button';
  closeBtn.textContent = '×';
  closeBtn.setAttribute('aria-label', '閉じる / Close');
  box.appendChild(img);
  box.appendChild(closeBtn);
  document.body.appendChild(box);

  var zoomed = false, scale = 1, tx = 0, ty = 0;

  function applyTransform() {
    img.style.transform = zoomed
      ? 'translate(' + tx + 'px,' + ty + 'px) scale(' + scale + ')'
      : '';
    img.classList.toggle('zoomed', zoomed);
  }
  function resetZoom() { zoomed = false; tx = 0; ty = 0; applyTransform(); }

  function open(src, alt) {
    img.src = src;
    img.alt = alt || '';
    resetZoom();
    box.classList.add('open');
    document.body.style.overflow = 'hidden';
  }
  function close() {
    box.classList.remove('open');
    document.body.style.overflow = '';
    resetZoom();
  }

  function largestSrc(el) {
    var best = el.currentSrc || el.src, bestW = 0;
    (el.getAttribute('srcset') || '').split(',').forEach(function (part) {
      var bits = part.trim().split(/\s+/);
      var w = parseInt(bits[1], 10) || 0;
      if (bits[0] && w > bestW) { bestW = w; best = bits[0]; }
    });
    return best;
  }

  targets.forEach(function (el) {
    el.addEventListener('click', function () { open(largestSrc(el), el.alt); });
  });

  closeBtn.addEventListener('click', close);
  box.addEventListener('click', function (e) { if (e.target === box) close(); });
  document.addEventListener('keydown', function (e) {
    if (e.key === 'Escape' && box.classList.contains('open')) close();
  });

  img.addEventListener('dblclick', function (e) {
    e.preventDefault();
    if (zoomed) { resetZoom(); return; }
    // 実寸がフィット表示より大きいときだけ、その倍率まで拡大する
    var fitW = img.clientWidth;
    scale = fitW && img.naturalWidth > fitW ? img.naturalWidth / fitW : 2;
    zoomed = true; tx = 0; ty = 0;
    applyTransform();
  });

  var dragging = false, startX = 0, startY = 0, startTx = 0, startTy = 0;
  img.addEventListener('pointerdown', function (e) {
    if (!zoomed) return;
    dragging = true;
    startX = e.clientX; startY = e.clientY; startTx = tx; startTy = ty;
    img.setPointerCapture(e.pointerId);
  });
  img.addEventListener('pointermove', function (e) {
    if (!dragging) return;
    tx = startTx + (e.clientX - startX);
    ty = startTy + (e.clientY - startY);
    applyTransform();
  });
  ['pointerup', 'pointercancel'].forEach(function (type) {
    img.addEventListener(type, function () { dragging = false; });
  });
})();
