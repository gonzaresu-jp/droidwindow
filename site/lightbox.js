// 画像タップ時の拡大表示。koinoyamai.love のメディア表示を土台に、
// 前後移動（ボタン／スワイプ／矢印キー）とピンチ・ダブルタップ拡大を足したもの。
(function () {
  var targets = Array.prototype.slice.call(
    document.querySelectorAll('.shot img, .gallery img'));
  if (!targets.length) return;

  var box = document.createElement('div');
  box.className = 'lightbox';
  box.setAttribute('role', 'dialog');
  box.setAttribute('aria-modal', 'true');
  var img = document.createElement('img');
  img.alt = '';
  img.draggable = false;
  function mkBtn(cls, label, text) {
    var b = document.createElement('button');
    b.className = cls; b.type = 'button'; b.textContent = text;
    b.setAttribute('aria-label', label);
    return b;
  }
  var closeBtn = mkBtn('close', '閉じる / Close', '×');
  var prevBtn = mkBtn('nav prev', '前の画像 / Previous', '‹');
  var nextBtn = mkBtn('nav next', '次の画像 / Next', '›');
  var count = document.createElement('div');
  count.className = 'count';
  box.appendChild(img);
  box.appendChild(closeBtn);
  box.appendChild(prevBtn);
  box.appendChild(nextBtn);
  box.appendChild(count);
  document.body.appendChild(box);

  var index = 0;
  var scale = 1, tx = 0, ty = 0;

  function apply() {
    img.style.transform = scale > 1
      ? 'translate(' + tx + 'px,' + ty + 'px) scale(' + scale + ')' : '';
    img.classList.toggle('zoomed', scale > 1);
  }
  function resetZoom() { scale = 1; tx = 0; ty = 0; apply(); }

  function largestSrc(el) {
    var best = el.currentSrc || el.src, bestW = 0;
    (el.getAttribute('srcset') || '').split(',').forEach(function (part) {
      var bits = part.trim().split(/\s+/);
      var w = parseInt(bits[1], 10) || 0;
      if (bits[0] && w > bestW) { bestW = w; best = bits[0]; }
    });
    return best;
  }

  function show(i) {
    index = (i + targets.length) % targets.length;
    img.src = largestSrc(targets[index]);
    img.alt = targets[index].alt || '';
    count.textContent = (index + 1) + ' / ' + targets.length;
    var multi = targets.length > 1;
    prevBtn.style.display = multi ? '' : 'none';
    nextBtn.style.display = multi ? '' : 'none';
    count.style.display = multi ? '' : 'none';
    resetZoom();
  }
  function open(i) {
    show(i);
    box.classList.add('open');
    document.body.style.overflow = 'hidden';
  }
  function close() {
    box.classList.remove('open');
    document.body.style.overflow = '';
    resetZoom();
  }

  targets.forEach(function (el, i) {
    el.addEventListener('click', function () { open(i); });
  });
  closeBtn.addEventListener('click', close);
  prevBtn.addEventListener('click', function () { show(index - 1); });
  nextBtn.addEventListener('click', function () { show(index + 1); });
  box.addEventListener('click', function (e) { if (e.target === box) close(); });
  document.addEventListener('keydown', function (e) {
    if (!box.classList.contains('open')) return;
    if (e.key === 'Escape') close();
    else if (e.key === 'ArrowLeft') show(index - 1);
    else if (e.key === 'ArrowRight') show(index + 1);
  });

  function toggleZoom() {
    if (scale > 1) { resetZoom(); return; }
    var fitW = img.clientWidth;
    scale = fitW && img.naturalWidth > fitW
      ? Math.min(img.naturalWidth / fitW, 4) : 2;
    tx = 0; ty = 0; apply();
  }
  // ダブルクリック／ダブルタップの拡大は下の pointerup（マウスも含む）でだけ判定する。
  // ここでも toggleZoom すると、マウスでは pointerup で拡大した直後に dblclick で戻ってしまう。
  // dblclick は既定の動作（画像の選択など）を止めるだけにする
  img.addEventListener('dblclick', function (e) { e.preventDefault(); });
  img.addEventListener('wheel', function (e) {
    e.preventDefault();
    scale = Math.max(1, Math.min(4, scale * (e.deltaY < 0 ? 1.15 : 0.87)));
    if (scale === 1) { tx = 0; ty = 0; }
    apply();
  }, { passive: false });

  // ポインタ操作: 1本指ドラッグ（拡大中はパン、未拡大は横スワイプで前後）、
  // 2本指ピンチで拡大、ダブルタップで拡大⇔フィット。
  var pointers = {};
  var startDist = 0, startScale = 1;
  var downX = 0, downY = 0, downTx = 0, downTy = 0, downTime = 0, moved = false;
  var lastTap = 0;

  function pointerList() {
    return Object.keys(pointers).map(function (k) { return pointers[k]; });
  }
  img.addEventListener('pointerdown', function (e) {
    pointers[e.pointerId] = { x: e.clientX, y: e.clientY };
    img.setPointerCapture(e.pointerId);
    var list = pointerList();
    if (list.length === 2) {
      startDist = Math.hypot(list[0].x - list[1].x, list[0].y - list[1].y);
      startScale = scale;
    } else if (list.length === 1) {
      downX = e.clientX; downY = e.clientY;
      downTx = tx; downTy = ty; downTime = Date.now(); moved = false;
    }
  });
  img.addEventListener('pointermove', function (e) {
    if (!pointers[e.pointerId]) return;
    pointers[e.pointerId] = { x: e.clientX, y: e.clientY };
    var list = pointerList();
    if (list.length === 2 && startDist > 0) {
      var d = Math.hypot(list[0].x - list[1].x, list[0].y - list[1].y);
      scale = Math.max(1, Math.min(4, startScale * d / startDist));
      if (scale === 1) { tx = 0; ty = 0; }
      apply();
      moved = true;
    } else if (list.length === 1) {
      var dx = e.clientX - downX, dy = e.clientY - downY;
      if (Math.abs(dx) > 6 || Math.abs(dy) > 6) moved = true;
      if (scale > 1 && moved) {
        tx = downTx + dx; ty = downTy + dy; apply();
      }
    }
  });
  function pointerEnd(e) {
    var wasSingle = pointerList().length === 1 && pointers[e.pointerId];
    var dx = e.clientX - downX, dy = e.clientY - downY;
    delete pointers[e.pointerId];
    if (!wasSingle) return;
    if (!moved && Date.now() - downTime < 300) {
      var now = Date.now();
      if (now - lastTap < 320) { toggleZoom(); lastTap = 0; }
      else lastTap = now;
    } else if (scale === 1 && Math.abs(dx) > 48 && Math.abs(dx) > Math.abs(dy) * 1.5) {
      show(index + (dx < 0 ? 1 : -1));
    }
  }
  img.addEventListener('pointerup', pointerEnd);
  img.addEventListener('pointercancel', function (e) { delete pointers[e.pointerId]; });
})();
