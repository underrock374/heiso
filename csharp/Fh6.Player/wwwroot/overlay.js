// 動画の上に重ねるテレメトリー(試作): アクセル・ブレーキ(・サイドブレーキ)の縦の棒、舵角の左右の棒、小さい摩擦円か荷重移動、速度とギア。
// 上の真ん中には、リプレイを表示しているときだけ、ゲームのレースの時計と、スタートからの距離(数字と、ゴールまでの距離に対する棒)を出す
// (C# の RaceDistanceSeries の rt・d・total。リプレイの映像にはタイムと進み具合が出ないため)。
// 下の箱の上(左寄せ)には、今のレースのコース図(真上から、北が上。走った所を青、今の位置を黄の点)。
// 重ねる表示の名前は、ゲームの画面に合わせて英字の略号にする(言語によらない)。
// 値は、グラフとコース図に使っている、C# が作った系列(横軸が今表示している動画の秒)を、ポインターと同じ行(app.js の indexAt)で引くだけ。
// 割り当てた動画(video_alt)を表示しているときも、C# がその動画の秒に直した系列を送るので、同じ行で合う。
// 小さい図の点と円は、右の欄の図(FrictionCircle.overlayInfo。C# の FrictionDynamic の値)と同じ。摩擦円か荷重移動かは、コース図の場所で選んでいる方。
// ON/OFF と場所(左下・右下)は画面の設定(C# の ViewSettings の overlay・overlayPos)。
// 部品(下の箱・コース図・上の時計と距離)はドラッグで動かせる。位置は映像の幅・高さに対する割合で overlayAt に保存し、場所を選び直すと消す。
// canvas はクリックを下へ通すので、ドラッグは動画の箱(.videoWrap)で受け、部品の上で押したときだけ動画へ渡さない。
"use strict";

const VideoOverlay = {
  canvas: null,
  video: null,
  on: false,
  pos: "bl",           // "bl"(左下)/ "br"(右下)
  _last: -1,

  // 見た目(css px。動画が小さいときは全体を縮める)
  look: { w: 312, h: 112, margin: 12, bottomGap: 64, refW: 720, topW: 380, topH: 44, map: 130, mapGap: 6 },
  _course: null,       // コース図の点の作り置き { race, pts: [x, z, 系列の位置, 線を切るか][], minX, maxX, minZ, maxZ }
  places: {},          // ドラッグで動かした位置 { box, map, top: { x, y }(映像に対する割合)}。無い部品は既定の位置
  _rects: {},          // 最後に描いた部品の場所(css px。動画の箱の左上から){ box, map, top: { x, y, w, h } }
  _drag: null,         // ドラッグ中 { key, dx, dy }(押した所と部品の左上の差)

  init(canvas, video) {
    this.canvas = canvas;
    this.video = video;
    new ResizeObserver(() => this.refresh()).observe(video);
    video.addEventListener("loadedmetadata", () => this.refresh());
    const wrap = video.parentElement;
    wrap.addEventListener("pointerdown", (e) => this._down(e), true);
    wrap.addEventListener("pointermove", (e) => this._move(e));
    wrap.addEventListener("pointerup", (e) => this._up(e));
    wrap.addEventListener("pointercancel", (e) => this._up(e));
    // 部品の上のクリック・ダブルクリックは動画へ渡さない(再生・一時停止や全画面にしない)
    for (const type of ["mousedown", "click", "dblclick"]) {
      wrap.addEventListener(type, (e) => {
        const [x, y] = this._at(e);
        if (this._hit(x, y)) { e.preventDefault(); e.stopPropagation(); }
      }, true);
    }
  },

  set(on, pos, places) {
    this.on = !!on;
    this.pos = pos === "br" ? "br" : "bl";
    this.places = places ? { ...places } : {};
    this.canvas.hidden = !this.on;
    this.refresh();
  },

  refresh() { this.draw(this._last); },

  /** 動画の中で映像が映っている所(object-fit: contain の黒帯を除く。css px) */
  _content() {
    const v = this.video, W = v.clientWidth, H = v.clientHeight;
    const vw = v.videoWidth, vh = v.videoHeight;
    if (!vw || !vh) return { x: 0, y: 0, w: W, h: H };
    const k = Math.min(W / vw, H / vh), w = vw * k, h = vh * k;
    return { x: (W - w) / 2, y: (H - h) / 2, w, h };
  },

  /** i: 今の行(系列の中の位置。-1 なら範囲の外) */
  draw(i) {
    this._last = i;
    const c = this.canvas;
    if (!c || !this.on) return;
    const dpr = devicePixelRatio || 1;
    const W = Math.max(1, Math.round(c.clientWidth * dpr)), H = Math.max(1, Math.round(c.clientHeight * dpr));
    if (c.width !== W || c.height !== H) { c.width = W; c.height = H; }
    const g = c.getContext("2d");
    g.clearRect(0, 0, W, H);
    const d = tdata;
    if (!d || i == null || i < 0 || c.clientWidth < 2) return;

    const L = this.look, box = this._content();
    const s = Math.min(1, box.w / L.refW) * dpr;   // 1 css px あたりの canvas の px
    const bw = L.w * s, bh = L.h * s, m = L.margin * s;
    this._rects = {};
    // 既定の位置: 下の箱は左下か右下(動画の操作の帯にかからないよう、下を少し空ける)
    const [x0, y0] = this._place("box", box, dpr, bw, bh,
      this.pos === "br" ? (box.x + box.w) * dpr - m - bw : box.x * dpr + m,
      (box.y + box.h) * dpr - Math.max(m, L.bottomGap * s) - bh);
    g.save();
    g.translate(x0, y0);

    // 下地
    g.fillStyle = "rgba(10,14,20,0.62)";
    g.beginPath();
    g.roundRect(0, 0, bw, bh, 8 * s);
    g.fill();

    const pad = 10 * s;
    const circleD = bh - pad * 2;
    this._drawCircle(g, s, pad, pad, circleD, i);
    const px = pad * 2 + circleD;
    const barsW = this._drawPedals(g, s, px, pad, bh - pad * 2, d, i);
    this._drawSpeed(g, s, px + barsW + pad, pad, bw - (px + barsW + pad) - pad, bh - pad * 2, d, i);
    g.restore();

    const r = this._raceAt(i);
    if (!r) return;
    // コース図: 既定は下の箱の上(左端にそろえる)
    const ms = L.map * s;
    const [mx, my] = this._place("map", box, dpr, ms, ms, x0, y0 - L.mapGap * s - ms);
    this._drawCourse(g, s, mx, my, ms, r, i);

    // 上の真ん中: レースの時計と距離(リプレイを表示しているときだけ)
    if (!this._isReplay()) return;
    const tw = L.topW * s, th = L.topH * s;
    const [tx, ty] = this._place("top", box, dpr, tw, th, (box.x + box.w / 2) * dpr - tw / 2, box.y * dpr + m);
    this._drawTop(g, s, tx, ty, tw, th, r);
  },

  /**
   * 部品の左上(canvas の px)。動かしてあればその位置(映像の中に収める)、無ければ既定の位置 (dx, dy)。
   * 当たり判定のために、css px の場所を _rects に残す
   */
  _place(key, box, dpr, w, h, dx, dy) {
    const p = this.places[key];
    let x = dx, y = dy;
    if (p && p.x != null && p.y != null) {
      x = Math.max(box.x * dpr, Math.min((box.x + box.w) * dpr - w, (box.x + p.x * box.w) * dpr));
      y = Math.max(box.y * dpr, Math.min((box.y + box.h) * dpr - h, (box.y + p.y * box.h) * dpr));
    }
    this._rects[key] = { x: x / dpr, y: y / dpr, w: w / dpr, h: h / dpr };
    return [x, y];
  },

  /** 動画の箱の中の位置(css px) */
  _at(e) {
    const r = this.video.getBoundingClientRect();
    return [e.clientX - r.left, e.clientY - r.top];
  },

  /** その位置にある部品の名前(上に描いたものから)。無ければ null */
  _hit(x, y) {
    if (!this.on) return null;
    for (const key of ["top", "map", "box"]) {
      const r = this._rects[key];
      if (r && x >= r.x && x <= r.x + r.w && y >= r.y && y <= r.y + r.h) return key;
    }
    return null;
  },

  _down(e) {
    if (e.button !== 0) return;
    const [x, y] = this._at(e), key = this._hit(x, y);
    if (!key) return;
    e.preventDefault();
    e.stopPropagation();   // 動画の再生・一時停止にしない
    const r = this._rects[key];
    this._drag = { key, dx: x - r.x, dy: y - r.y };
    try { this.video.parentElement.setPointerCapture(e.pointerId); } catch { /* 捕まえられなくても、動画の箱の中でなら動かせる */ }
  },

  _move(e) {
    const [x, y] = this._at(e);
    if (!this._drag) {
      this.video.parentElement.style.cursor = this._hit(x, y) ? "move" : "";
      return;
    }
    const box = this._content(), k = this._drag.key;
    this.places = { ...this.places, [k]: { x: (x - this._drag.dx - box.x) / box.w, y: (y - this._drag.dy - box.y) / box.h } };
    this.refresh();
  },

  _up(e) {
    if (!this._drag) return;
    this._drag = null;
    const wrap = this.video.parentElement;
    try { if (wrap.hasPointerCapture(e.pointerId)) wrap.releasePointerCapture(e.pointerId); } catch { }
    // 映像の中に収めた位置で覚える
    const box = this._content(), round = (v) => Math.round(v * 10000) / 10000;
    const places = {};
    for (const [key, r] of Object.entries(this._rects)) {
      if (this.places[key]) places[key] = { x: round((r.x - box.x) / box.w), y: round((r.y - box.y) / box.h) };
    }
    this.places = places;
    if (this.onMoved) this.onMoved(places);
  },

  /** ドラッグで動かし終えたとき(設定に保存する)。places = { box, map, top } の動かした分 */
  onMoved: null,

  /** 表示している映像がリプレイか(割り当てたリプレイか、リプレイを書き出したパッケージ。videos.js の replayVideo。C# が決める) */
  _isReplay() {
    return typeof replayVideo !== "undefined" && replayVideo;
  },

  /** 行 i を含むレースの、そのときのレースの時計(秒)と距離(m)。レースの外なら null。停止区間の行は、その手前の値 */
  _raceAt(i) {
    for (const r of races) {
      const I = r.dist.i;
      if (!I.length || i < I[0] || i > I[I.length - 1]) continue;
      let lo = 0, hi = I.length - 1;   // I[j] <= i の最大の j(二分探索)
      while (lo < hi) {
        const mid = (lo + hi + 1) >> 1;
        if (I[mid] <= i) lo = mid; else hi = mid - 1;
      }
      return { race: r, time: r.dist.rt ? r.dist.rt[lo] : null, dist: r.dist.d[lo], total: r.dist.total ?? null };
    }
    return null;
  },

  /** レースの、最後まで残った走りの行の位置(コース図の線)。レースが変わったときだけ作る */
  _courseOf(race) {
    if (this._course && this._course.race === race && this._course.data === tdata) return this._course;
    const d = tdata, { i: I, k: K } = race.dist, pts = [];
    let minX = Infinity, maxX = -Infinity, minZ = Infinity, maxZ = -Infinity, gap = true;
    for (let j = 0; j < I.length; j++) {
      const p = I[j], x = d.x[p], z = d.z[p];
      if (!K[j] || x == null || z == null) { gap = true; continue; }
      pts.push([x, z, p, gap || (breakRows && breakRows[p] === 1)]);
      gap = false;
      minX = Math.min(minX, x); maxX = Math.max(maxX, x); minZ = Math.min(minZ, z); maxZ = Math.max(maxZ, z);
    }
    this._course = { race, data: d, pts, minX, maxX, minZ, maxZ };
    return this._course;
  },

  /** コース図(左上の角 x, y、一辺 S)。北が上、東が右(coursemap.js と同じ向き)。row より前に走った所を青に */
  _drawCourse(g, s, x, y, S, r, row) {
    const c = this._courseOf(r.race);
    if (c.pts.length < 2) return;
    g.fillStyle = "rgba(10,14,20,0.62)";
    g.beginPath();
    g.roundRect(x, y, S, S, 8 * s);
    g.fill();
    const pad = 10 * s, span = Math.max(c.maxX - c.minX, c.maxZ - c.minZ, 1);
    const k = (S - pad * 2) / span;
    const cx = x + S / 2, cy = y + S / 2, mx = (c.minX + c.maxX) / 2, mz = (c.minZ + c.maxZ) / 2;
    const px = (wx) => cx + (wx - mx) * k, py = (wz) => cy - (wz - mz) * k;
    const line = (from, to, color, width) => {
      g.strokeStyle = color;
      g.lineWidth = width;
      g.lineJoin = "round";
      g.beginPath();
      for (let j = from; j < to; j++) {
        const [wx, wz, , brk] = c.pts[j];
        if (j === from || brk) g.moveTo(px(wx), py(wz)); else g.lineTo(px(wx), py(wz));
      }
      g.stroke();
    };
    // 走った所 = 今の行より前の点(二分探索)
    let lo = 0, hi = c.pts.length;
    while (lo < hi) { const mid = (lo + hi) >> 1; if (c.pts[mid][2] <= row) lo = mid + 1; else hi = mid; }
    line(0, c.pts.length, "rgba(200,206,216,0.55)", 2 * s);
    if (lo > 1) line(0, lo, "#6cb2ff", 2.5 * s);
    const d = tdata;
    if (d.x[row] == null || d.z[row] == null) return;
    g.beginPath();
    g.arc(px(d.x[row]), py(d.z[row]), 4.5 * s, 0, Math.PI * 2);
    g.fillStyle = "#ffcc33";
    g.strokeStyle = "#000";
    g.lineWidth = s;
    g.fill(); g.stroke();
  },

  /** 上の真ん中の箱: 1 段目に時計と距離(今 / ゴールまで)、2 段目に距離の棒(ゴールまでの距離が分からなければ棒は出さない) */
  _drawTop(g, s, x, y, w, h, r) {
    const hasBar = r.total != null && r.total > 0;
    if (!hasBar) h = h * 0.62;
    g.fillStyle = "rgba(10,14,20,0.62)";
    g.beginPath();
    g.roundRect(x, y, w, h, 6 * s);
    g.fill();
    const pad = 10 * s, base = y + 20 * s;
    g.textAlign = "left";
    g.font = `${9 * s}px "Yu Gothic UI", sans-serif`;
    g.fillStyle = "rgba(230,232,235,0.75)";
    g.fillText("TIME", x + pad, base);
    g.fillText("DIST", x + w * 0.42, base);
    g.font = `600 ${15 * s}px "Yu Gothic UI", sans-serif`;
    g.fillStyle = "#ffffff";
    g.fillText(fmtTime(r.time), x + pad + 28 * s, base);
    g.fillText(hasBar ? `${Units.fmtDist(r.dist)} / ${Units.fmtDist(r.total)}` : Units.fmtDist(r.dist), x + w * 0.42 + 28 * s, base);
    if (!hasBar) return;
    const by = y + h - 14 * s, bw = w - pad * 2, bh = 6 * s;
    const frac = Math.max(0, Math.min(1, r.dist / r.total));
    g.fillStyle = "rgba(255,255,255,0.15)";
    g.fillRect(x + pad, by, bw, bh);
    g.fillStyle = "#6cb2ff";
    g.fillRect(x + pad, by, bw * frac, bh);
  },

  /** 小さい摩擦円か荷重移動(左上の角 x, y、直径 D) */
  _drawCircle(g, s, x, y, D, i) {
    const r = D / 2, cx = x + r, cy = y + r;
    const f = FrictionCircle.overlayInfo(i);
    g.lineWidth = Math.max(1, s);
    g.strokeStyle = "rgba(255,255,255,0.22)";
    g.beginPath();
    g.moveTo(cx - r, cy); g.lineTo(cx + r, cy);
    g.moveTo(cx, cy - r); g.lineTo(cx, cy + r);
    g.stroke();
    g.fillStyle = "rgba(230,232,235,0.85)";
    g.font = `${10 * s}px "Yu Gothic UI", sans-serif`;
    g.textAlign = "left";
    g.fillText(!f ? "" : f.kind === "gg" ? "G-G" : "LOAD", x, y + 9 * s);
    if (!f) return;
    const k = (r * 0.97) / f.scaleMax;   // 値 1 あたりの px
    if (f.base != null) {
      g.strokeStyle = "rgba(207,214,228,0.55)";
      g.lineWidth = 1.5 * s;
      g.beginPath(); g.arc(cx, cy, f.base * k, 0, Math.PI * 2); g.stroke();
    }
    if (f.ring != null && f.group !== 0) {
      g.strokeStyle = GG_RING_COLOR[f.group] || "#ccc";
      g.lineWidth = 2 * s;
      g.beginPath(); g.arc(cx, cy, f.ring * k, 0, Math.PI * 2); g.stroke();
    }
    if (f.x == null) return;
    // 表示の上限より外は縁に丸める(右の欄の図と同じ)
    const mag = Math.hypot(f.x, f.y), cap = f.scaleMax * 0.985, q = mag > cap ? cap / mag : 1;
    const dx = cx + f.x * q * k, dy = cy - f.y * q * k;
    g.beginPath();
    g.arc(dx, dy, 5 * s, 0, Math.PI * 2);
    g.fillStyle = f.over ? GG_SLIP_COLOR : "#ffcc33";
    g.strokeStyle = "#000";
    g.lineWidth = s;
    g.fill(); g.stroke();
  },

  /** アクセル・ブレーキ(・サイドブレーキ)の縦の棒(0〜100%)。描いた幅を返す */
  _drawPedals(g, s, x, y, h, d, i) {
    const bars = [{ v: d.accel[i], color: "#3cc68a", name: "THR" }, { v: d.brake[i], color: "#ff6b6b", name: "BRK" }];
    if (d.handbrake) bars.push({ v: d.handbrake[i], color: "#ffa94d", name: "HB" });
    const w = 16 * s, gap = 8 * s, labelH = 12 * s, bh = h - labelH;
    g.font = `${8 * s}px "Yu Gothic UI", sans-serif`;
    g.textAlign = "center";
    bars.forEach((b, k) => {
      const bx = x + k * (w + gap);
      g.fillStyle = "rgba(255,255,255,0.12)";
      g.fillRect(bx, y, w, bh);
      const frac = b.v == null ? 0 : Math.max(0, Math.min(1, b.v / 100));
      g.fillStyle = b.color;
      g.fillRect(bx, y + bh * (1 - frac), w, bh * frac);
      g.fillStyle = "rgba(230,232,235,0.85)";
      g.fillText(b.name, bx + w / 2, y + h - 1 * s);
    });
    return bars.length * (w + gap) - gap;
  },

  /** 速度とギア(数字)、その下に舵角の左右の棒 */
  _drawSpeed(g, s, x, y, w, h, d, i) {
    const speed = d.speed[i];
    const gear = d.gear[i] == null ? (speed != null ? "–" : "-") : String(d.gear[i]);
    g.fillStyle = "#ffffff";
    g.textAlign = "right";
    g.font = `600 ${30 * s}px "Yu Gothic UI", sans-serif`;
    const num = speed == null || !isFinite(speed) ? "-" : Units.speedOf(speed).toFixed(0);
    g.fillText(num, x + w - 30 * s, y + 30 * s);
    g.font = `${11 * s}px "Yu Gothic UI", sans-serif`;
    g.fillStyle = "rgba(230,232,235,0.85)";
    g.fillText(Units.speedLabel(), x + w - 30 * s, y + 44 * s);
    // ギア
    g.textAlign = "center";
    g.fillStyle = "#ffcc33";
    g.font = `600 ${24 * s}px "Yu Gothic UI", sans-serif`;
    g.fillText(gear, x + w - 11 * s, y + 28 * s);

    // 舵角(-100〜100%。右が正)。真ん中から左右へ伸ばす
    const sy = y + h - 12 * s, sh = 8 * s, mid = x + w / 2;
    g.fillStyle = "rgba(255,255,255,0.12)";
    g.fillRect(x, sy, w, sh);
    const st = d.steer[i];
    if (st != null) {
      const frac = Math.max(-1, Math.min(1, st / 100));
      g.fillStyle = "#c792ea";
      g.fillRect(Math.min(mid, mid + frac * (w / 2)), sy, Math.abs(frac) * (w / 2), sh);
    }
    g.fillStyle = "rgba(255,255,255,0.7)";
    g.fillRect(mid - s / 2, sy - 2 * s, Math.max(1, s), sh + 4 * s);
    g.font = `${9 * s}px "Yu Gothic UI", sans-serif`;
    g.fillStyle = "rgba(230,232,235,0.85)";
    g.textAlign = "left";
    g.fillText("STEER", x, sy - 3 * s);
  },
};

// ---- 画面の部品 ----

VideoOverlay.init($("videoOverlay"), video);
VideoOverlay.set(settings.overlay, settings.overlayPos, settings.overlayAt);
VideoOverlay.onMoved = (places) => {
  settings.overlayAt = places;
  saveSettings();
};
$("overlayBtn").classList.toggle("on", !!settings.overlay);
$("overlayPos").value = VideoOverlay.pos;
$("overlayBtn").onclick = () => {
  settings.overlay = !settings.overlay;
  saveSettings();
  $("overlayBtn").classList.toggle("on", settings.overlay);
  VideoOverlay.set(settings.overlay, settings.overlayPos, settings.overlayAt);
};
// 場所を選び直したら、ドラッグで動かした位置は消して既定の位置に戻す
$("overlayPos").onchange = (e) => {
  settings.overlayPos = e.target.value;
  settings.overlayAt = null;
  saveSettings();
  VideoOverlay.set(settings.overlay, settings.overlayPos, null);
};
