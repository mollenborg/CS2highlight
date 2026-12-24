// The bullet in a flight of the bullet camera (see BulletCamera.cs), drawn on a transparent canvas over the game, and its
// sounds. The app puts this script in the overlay page and gives it the flight: where the camera and the bullet are in
// every frame. The page waits for the moment CS2 starts to fly the camera and then keeps time by itself.
//
// A real bullet would be a few pixels long. This one leaves the barrel in about its own size, grows in the middle of the
// flight so the names on it can be read, and is small again when it hits. The plain one has no names and does not grow: it is
// drawn exactly where it is, so it follows its straight line. The camera stops before the victim; there the bullet flies on alone.
(function (root, make) {
  if (typeof module === 'object') module.exports = make(); else root.Cs2hlBullet = make();
})(this, function () {
  'use strict';

  // ---------- small helpers ----------
  const clamp = (x, a, b) => Math.min(b, Math.max(a, x));
  const mix = (a, b, t) => a + (b - a) * t;
  const soft = (a, b, x) => { const t = clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); };
  const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
  const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
  const unit = a => { const l = Math.hypot(...a) || 1; return [a[0] / l, a[1] / l, a[2] / l]; };

  // ---------- the camera ----------

  /** Turns places on the map into places on the screen. CS2 shows 73.74 degrees up and down, on every widescreen. */
  function lens(cam, w, h) {
    const p = cam[3] * Math.PI / 180, y = cam[4] * Math.PI / 180, sp = Math.sin(p), cp = Math.cos(p), sy = Math.sin(y), cy = Math.cos(y);
    const f = [cp * cy, cp * sy, -sp], r = [sy, -cy, 0], u = [sp * cy, sp * sy, cp], focal = h / 2 / 0.75;
    const turn = v => [dot(v, r), dot(v, u), dot(v, f)];                   // right, up, ahead
    const screen = c => ({ x: w / 2 + c[0] / c[2] * focal, y: h / 2 - c[1] / c[2] * focal, depth: c[2] });
    return { turn, screen, focal, see: q => turn([q[0] - cam[0], q[1] - cam[1], q[2] - cam[2]]) };
  }

  const between = (list, i) => {
    const a = clamp(Math.floor(i), 0, list.length - 1), b = Math.min(a + 1, list.length - 1), t = clamp(i - a, 0, 1), p = list[a], q = list[b];
    if (!p || !q) return p || q || null;
    return p.map((v, k) => k === 4 ? v + ((q[k] - v + 540) % 360 - 180) * t : mix(v, q[k], t));
  };

  // ---------- the bullet itself ----------

  const THICK = 0.15;                        // half its width, as part of its length
  const SEAMS = [0.4, 0.475];
  const TEXT = [0.035, 0.385];               // where the names are, from the tail (0) to the tip (1)

  /** Half a slice through it, from the middle of the tail to the tip: [along, out, the surface's direction along, out]. */
  const PROFILE = (() => {
    const p = [[0.004, 0, -1, 0], [0.004, THICK * 0.45, -1, 0], [0.0015, THICK * 0.62, -0.97, -0.2], [0, THICK * 0.76, -1, 0]], round = 0.022;
    for (let i = 0; i <= 8; i++) { const a = i / 8 * Math.PI / 2; p.push([round * (1 - Math.cos(a)), THICK - round + round * Math.sin(a), -Math.cos(a), Math.sin(a)]); }
    const at = l => {                        // the side: straight, and then a long curve to a blunt tip
      const t = clamp((l - 0.46) / 0.565, 0, 1), nose = clamp((l - 0.972) / 0.028, 0, 1);
      return THICK * Math.pow(1 - Math.pow(t, 2.15), 0.8) * Math.sqrt(1 - nose * nose);
    };
    for (let i = 1; i <= 110; i++) {
      const l = round + (0.9975 - round) * (1 - Math.pow(1 - i / 110, 1.6)), e = 0.0006, n = Math.hypot(1, (at(l + e) - at(l - e)) / (2 * e));
      p.push([l, at(l), -(at(l + e) - at(l - e)) / (2 * e) / n, 1 / n]);
    }
    p.push([1, 0, 1, 0]);
    return p;
  })();

  /** A name from a demo: no control characters, not too long. */
  function tidy(name) {
    const c = Array.from(String(name || '').normalize('NFC').replace(/[\p{C}\p{Zl}\p{Zp}]/gu, '').replace(/\s+/gu, ' ').trim());
    return c.length > 16 ? c.slice(0, 15).join('').trimEnd() + '…' : c.join('');
  }

  /** The names as they are engraved, rolled out: black where metal is cut away. One on each side. None on the plain bullet. */
  function engraving(names, left) {
    const W = 1024, H = 2048, c = document.createElement('canvas');
    c.width = W; c.height = H;
    const x = c.getContext('2d'), alongPx = W / (TEXT[1] - TEXT[0]), roundPx = H / (2 * Math.PI * THICK);
    x.fillStyle = '#fff'; x.fillRect(0, 0, W, H); x.fillStyle = '#000';
    x.textAlign = 'center'; x.textBaseline = 'alphabetic';
    const line = (text, high, weight, dy) => {
      x.save(); x.translate(0, dy * roundPx); x.scale(alongPx / roundPx, 1);
      x.font = `${weight} ${high * roundPx}px "Inter","Segoe UI","Noto Sans","DejaVu Sans",Arial,sans-serif`;
      const fit = Math.min(1, 0.95 * W * roundPx / alongPx / Math.max(1, x.measureText(text).width));
      x.scale(fit, Math.max(fit, 0.75)); x.fillText(text, 0, 0); x.restore();
    };
    if (names) [[0.25, 'to', names.to], [0.75, 'from', names.from]].forEach(([at, small, big]) => {
      x.save(); x.translate(W / 2, H * at);
      if (left) x.rotate(Math.PI);           // read from left to right, whichever way it flies
      line(small, 0.034, 500, -0.04); line(big, 0.092, 600, 0.045);
      x.restore();
    });
    return c;
  }

  const VERTEX = `
    attribute vec4 a; attribute float turn;
    uniform vec3 axis, up, side; uniform float fit;
    varying vec3 spot, normal; varying vec2 place;
    void main() {
      vec3 out_ = up * cos(turn) + side * sin(turn);
      spot = axis * (a.x - .5) + out_ * a.y; normal = axis * a.z + out_ * a.w; place = vec2(a.x, turn);
      float w = 1. + spot.z / 5.;                                         // it is looked at from five lengths away
      gl_Position = vec4(spot.xy * 2. / fit, spot.z * .5 * w, w);
    }`;

  // Polished copper has hardly any color of its own: what is seen is what it mirrors, so that is what is made up here
  const FRAGMENT = `
    precision highp float;
    varying vec3 spot, normal; varying vec2 place;
    uniform vec3 axis, up, side; uniform float roll; uniform sampler2D names;
    float hash(vec2 p) { p = fract(p * vec2(123.34, 456.21)); p += dot(p, p + 45.32); return fract(p.x * p.y); }
    float noise(vec2 p) {
      vec2 i = floor(p), f = fract(p); f = f * f * (3. - 2. * f);
      return mix(mix(hash(i), hash(i + vec2(1, 0)), f.x), mix(hash(i + vec2(0, 1)), hash(i + vec2(1, 1)), f.x), f.y);
    }
    float band(float x, float at, float wide, float soft) { return smoothstep(at - wide - soft, at - wide, x) * (1. - smoothstep(at + wide, at + wide + soft, x)); }
    // The surroundings: a bright sky, trees and walls around, and ground with some light on it
    vec3 around(vec3 r, float blur) {
      float y = r.y + .05 * (noise(r.xz * 2.6 + 7.) - .5);
      vec3 c = mix(vec3(.15, .13, .11), vec3(.4, .42, .45), smoothstep(-.12 - blur, .55 + blur, y));
      c = mix(c, vec3(.07, .055, .045), .85 * band(y, -.02, .07, .2 + blur));
      c += vec3(1.9, 1.85, 1.7) * band(y, .66, .035, .13 + blur) * (.8 + .4 * noise(r.xz * 1.7));
      c += vec3(.5, .45, .37) * band(y, -.47, .04, .15 + blur);
      c *= mix(1., .25, smoothstep(-.7, -1.05, y));
      return c;
    }
    void main() {
      vec3 n = normalize(normal), eye = normalize(vec3(0., 0., -5.) - spot);
      float l = place.x, side_ = step(.02, l) * smoothstep(1., .9, l), v = .25 + roll - place.y / 6.2831853;

      // Marks from the lathe, and the two seams where the jacket is pressed
      n = normalize(n + axis * side_ * .022 * (noise(vec2(l * 620., 3.)) - .5));
      float seam = 0., edge = 0.;
      for (int i = 0; i < 2; i++) {
        float d = (l - (i == 0 ? ${SEAMS[0].toFixed(3)} : ${SEAMS[1].toFixed(3)})) / .0022;
        seam += exp(-d * d); edge += d * exp(-d * d * .5);
      }
      n = normalize(n - axis * edge * .35);

      // The engraved names, with an edge that catches the light
      vec2 uv = vec2((l - ${TEXT[0].toFixed(3)}) / ${(TEXT[1] - TEXT[0]).toFixed(3)}, v), e = vec2(.0022, .0011);
      float on = step(0., uv.x) * step(uv.x, 1.) * step(.02, l);
      float cut = on * (1. - texture2D(names, uv).r);
      float du = on * (texture2D(names, uv + vec2(e.x, 0.)).r - texture2D(names, uv - vec2(e.x, 0.)).r);
      float dv = on * (texture2D(names, uv + vec2(0., e.y)).r - texture2D(names, uv - vec2(0., e.y)).r);
      n = normalize(n - axis * du * .4 + cross(axis, n) * dv * .4);

      vec3 r = reflect(-eye, n);
      float worn = mix(.5, noise(vec2(l * 9., v * 14.)) * .6 + noise(vec2(l * 38., v * 60.)) * .4, side_);
      vec3 light = mix(around(r, .02), around(r, .45), .14 + .22 * worn);
      vec3 metal = mix(vec3(.82, .36, .075), vec3(.88, .43, .11), worn);
      float rim = pow(1. - max(dot(n, eye), 0.), 5.);
      vec3 c = light * mix(metal, vec3(1.), rim * .6);
      c *= 1. - .6 * seam; c = mix(c, c * .12 + vec3(.012, .005, .002), cut);
      if (dot(normal, axis) < -.6) c *= .75;     // the tail is less polished

      c *= 1.12; float top = max(c.r, max(c.g, c.b));                        // bright light fades softly to white
      float soft = top < .5 ? top : 1. - .5 * exp(-(top - .5) * 1.6);
      c = mix(c * soft / max(top, .001), soft * vec3(1., .94, .8), .6 * smoothstep(.7, 1.9, top));
      gl_FragColor = vec4(pow(clamp(c, 0., 1.), vec3(1. / 2.2)), 1.);
    }`;

  /** The way it is turned: `up` is the side toward the viewer. */
  function frameOf(axis) {
    const d = -axis[2], up = [-axis[0] * d, -axis[1] * d, -1 - axis[2] * d], u = Math.hypot(...up) < 0.02 ? [0, 1, 0] : unit(up);
    return { up: u, side: cross(axis, u) };
  }

  /** Room around it in its picture, so nothing is cut off. */
  const FIT = 1.2;

  /**
   * The bullet for these names (null = none). `show(x, axis, size, roll)` draws it around the middle (0, 0) of x: `axis` is where it points
   * (right, up, ahead), `size` its length in pixels seen from the side, and `roll` how far it has turned: 0 shows the
   * first name, 0.5 the other. Without WebGL it is a simpler picture, and `plain` is true.
   */
  function build(names, left, plain) {
    const canvas = document.createElement('canvas'), gl = plain ? null : canvas.getContext('webgl', { alpha: true, antialias: true, premultipliedAlpha: true });
    const simple = { plain: true, show: (x, axis, size, roll) => sketch(x, names, left, axis, size, roll) };
    if (!gl) return simple;
    const program = gl.createProgram();
    for (const [kind, text] of [[gl.VERTEX_SHADER, VERTEX], [gl.FRAGMENT_SHADER, FRAGMENT]]) {
      const s = gl.createShader(kind);
      gl.shaderSource(s, text); gl.compileShader(s); gl.attachShader(program, s);
      if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) { console.log('bullet: ' + gl.getShaderInfoLog(s)); return simple; }
    }
    gl.linkProgram(program);
    if (!gl.getProgramParameter(program, gl.LINK_STATUS)) return simple;
    gl.useProgram(program);

    const around = 96, data = [], index = [];
    PROFILE.forEach((p, k) => {
      for (let i = 0; i <= around; i++) {
        data.push(...p, i / around * 2 * Math.PI);
        if (k && i) { const a = (k - 1) * (around + 1) + i, b = a + around + 1; index.push(a - 1, a, b, a - 1, b, b - 1); }
      }
    });
    gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer()); gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(data), gl.STATIC_DRAW);
    gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, gl.createBuffer()); gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, new Uint16Array(index), gl.STATIC_DRAW);
    [['a', 4, 0], ['turn', 1, 16]].forEach(([name, n, from]) => {
      const at = gl.getAttribLocation(program, name);
      gl.enableVertexAttribArray(at); gl.vertexAttribPointer(at, n, gl.FLOAT, false, 20, from);
    });
    gl.bindTexture(gl.TEXTURE_2D, gl.createTexture());
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, engraving(names, left));
    gl.generateMipmap(gl.TEXTURE_2D);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    const sharp = gl.getExtension('EXT_texture_filter_anisotropic');
    if (sharp) gl.texParameterf(gl.TEXTURE_2D, sharp.TEXTURE_MAX_ANISOTROPY_EXT, 8);
    gl.enable(gl.DEPTH_TEST); gl.clearColor(0, 0, 0, 0);
    const set = name => gl.getUniformLocation(program, name), at = { axis: set('axis'), up: set('up'), side: set('side'), roll: set('roll'), fit: set('fit') };
    gl.uniform1f(at.fit, FIT);

    const show = (x, axis, size, roll) => {
      if (gl.isContextLost()) return simple.show(x, axis, size, roll);
      const q = Math.max(8, Math.ceil(size * FIT)), room = Math.ceil(q / 256) * 256, f = frameOf(axis);
      if (canvas.width < room) canvas.width = canvas.height = room;
      gl.viewport(0, canvas.height - q, q, q);
      gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
      gl.uniform3fv(at.axis, axis); gl.uniform3fv(at.up, f.up); gl.uniform3fv(at.side, f.side); gl.uniform1f(at.roll, roll);
      gl.drawElements(gl.TRIANGLES, index.length, gl.UNSIGNED_SHORT, 0);
      x.drawImage(canvas, 0, 0, q, q, -size * FIT / 2, -size * FIT / 2, size * FIT, size * FIT);
    };
    /** Milliseconds for one large picture, the best of four. Many means that the processor draws it, and then it is too slow. */
    const test = () => {
      const x = document.createElement('canvas').getContext('2d');
      let ms = 1e9;
      for (let i = 0; i < 4; i++) { const t = performance.now(); show(x, [1, 0, 0], 640, 0); gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array(4)); ms = Math.min(ms, performance.now() - t); }
      return ms;
    };
    return { plain: false, show, test };
  }

  /** The simple picture: the outline with bands of light along it, and the name on top. */
  function sketch(x, names, left, axis, size, roll) {
    const f = frameOf(axis), flat = Math.hypot(axis[0], axis[1]);
    const at = (l, a, r) => {
      const c = Math.cos(a) * r, s = Math.sin(a) * r, p = [0, 1, 2].map(k => axis[k] * (l - 0.5) + f.up[k] * c + f.side[k] * s), z = 5 / (5 + p[2]);
      return [p[0] * z * size, -p[1] * z * size];
    };
    const bands = (g, dim) => [[0, 70, 34, 14], [0.12, 176, 98, 46], [0.24, 255, 214, 164], [0.36, 196, 116, 58], [0.62, 128, 68, 30], [0.76, 206, 134, 76], [0.88, 122, 64, 28], [1, 58, 28, 12]]
      .forEach(([k, r, gr, b]) => g.addColorStop(k, `rgb(${r * dim},${gr * dim},${b * dim})`));
    x.save();
    if (flat > 0.05) {
      const one = at(0.3, Math.PI / 2, THICK), two = at(0.3, -Math.PI / 2, THICK), [a, b] = one[1] < two[1] ? [one, two] : [two, one];
      const g = x.createLinearGradient(...a, ...b); bands(g, 1);
      x.fillStyle = g; x.beginPath();
      PROFILE.forEach(p => x.lineTo(...at(p[0], Math.PI / 2, p[1]))); PROFILE.slice().reverse().forEach(p => x.lineTo(...at(p[0], -Math.PI / 2, p[1])));
      x.closePath(); x.fill();
    }
    x.beginPath(); for (let i = 0; i < 48; i++) x.lineTo(...at(0, i / 24 * Math.PI, THICK * 0.95));
    x.closePath();
    if (axis[2] > 0) { const c = at(0, 0, 0), g = x.createLinearGradient(0, c[1] - THICK * size, 0, c[1] + THICK * size); bands(g, 0.7); x.fillStyle = g; x.fill(); }
    if (names && flat > 0.35) {
      const second = Math.abs(roll) % 1 > 0.25 && Math.abs(roll) % 1 < 0.75, m = at((TEXT[0] + TEXT[1]) / 2, 0, THICK);
      x.translate(m[0], m[1]); x.rotate(Math.atan2(-axis[1], axis[0]) + (left ? Math.PI : 0)); x.scale(flat, 1);
      x.font = `600 ${0.08 * size}px "Inter","Segoe UI","Noto Sans","DejaVu Sans",Arial,sans-serif`;
      x.textAlign = 'center'; x.textBaseline = 'middle'; x.fillStyle = 'rgba(46,20,6,.88)';
      x.fillText(second ? names.from : names.to, 0, 0, size * (TEXT[1] - TEXT[0]) * 0.95);
    }
    x.restore();
  }

  // ---------- one frame ----------

  /** Where it points. Large, it is turned a little toward the side, or the names would be too short to read. */
  function pointing(L, flight, big) {
    const a = L.turn(flight.ahead);
    if (flight.view !== 'victim') {          // straight from behind it would only be a round plate
      const more = Math.max(0, 0.34 - Math.hypot(a[0], a[1])) * (1 - big);
      a[0] += more * (a[0] < -0.02 ? -0.6 : 0.6); a[1] += more * 0.8;
    }
    if (flight.view === 'behind') return unit([a[0] + 0.42 * big, a[1] + 0.34 * big, a[2]]);
    if (flight.view === 'victim') return unit([a[0], a[1], a[2] * 0.55]);
    return unit([a[0], a[1] + 0.06 * big, a[2] * mix(1, 0.42, big)]);
  }

  /**
   * @param flight fps, hit (the frame where it hits), cam [[x,y,z,pitch,yaw]…], path [[x,y,z] or null…], from [x,y,z], view,
   *   plain (its own size, without names)
   * @param bullet from build()
   * @param t seconds since CS2 started the flight
   */
  function draw(x, w, h, flight, bullet, t) {
    x.clearRect(0, 0, w, h);
    const i = t * flight.fps, last = flight.cam.length - 1;
    if (i < 0) return;
    const L = lens(between(flight.cam, Math.min(i, last)), w, h);
    const first = flight.path.findIndex(p => p), done = flight.hit;
    if (i >= first && i < done) (flight.plain ? flyPlain : fly)(x, L, w, h, flight, bullet, i, (i - first) / (done - first));
    flash(x, L, w, h, flight, (i - first) / flight.fps);
  }

  /** Both kinds get smaller on the last bit, more than the distance alone would make them. */
  const shrink = part => 1 - 0.4 * soft(0.72, 1, part);

  /** @param part how far it has come, 0–1 */
  function fly(x, L, w, h, flight, bullet, i, part) {
    const c = L.see(between(flight.path, i)), victim = flight.view === 'victim', behind = flight.view === 'behind';
    const big = victim ? 0 : soft(0.17, 0.36, part) * (1 - soft(0.66, 0.88, part));
    const real = c[2] > 8 ? L.screen(c) : null;
    if (!real && big < 0.02) return;

    // Its own size: about two feet, larger than life but in proportion. In the middle more than half of the picture's height.
    const small = real ? clamp(24 * shrink(part) * L.focal / Math.hypot(...c), h * 0.05, h * 0.5) : h * 0.3;
    const size = victim ? h * mix(0.05, 0.24, Math.pow(part, 1.8)) * (1 - 0.6 * soft(0.85, 1, part))
      : Math.exp(mix(Math.log(small), Math.log(h * (behind ? 0.58 : 0.68)), big));
    const px = mix(real ? real.x : w / 2, w * 0.5, 0.72 * big), py = mix(real ? real.y : h / 2, h * (behind ? 0.64 : 0.54), 0.8 * big);
    if (px < -size || px > w + size || py < -size || py > h + size) return;

    // It turns fast when small, and slowly past the two names when large
    const names = clamp((part - 0.3) / 0.4, 0, 1), calm = names < 0.5 ? 2 * names * names : 1 - 2 * (1 - names) * (1 - names);
    const roll = part < 0.3 ? (part - 0.3) * 9 - 0.04 : part > 0.7 ? 0.54 + (part - 0.7) * 9 : mix(-0.04, 0.54, mix(names, soft(0.36, 0.64, names), 0.75) * 0.9 + calm * 0.1);
    x.save(); x.translate(px, py);
    bullet.show(x, pointing(L, flight, big), size, roll);
    x.restore();
  }

  /** The plain bullet: about two feet long, with its middle and its direction exactly on its path. */
  function flyPlain(x, L, w, h, flight, bullet, i, part) {
    const c = L.see(between(flight.path, i)), far = Math.hypot(...c);
    if (c[2] <= 8) return;
    const size = clamp(24 * shrink(part) * L.focal / far, h * 0.05, h * 0.5), p = L.screen(c);   // never too small to see
    if (p.x < -size || p.x > w + size || p.y < -size || p.y > h + size) return;

    // How much of its side is seen depends on where it is in the picture, not only on where the camera points
    const a = L.turn(flight.ahead), ahead = dot(a, c) / far, side = Math.sqrt(Math.max(0, 1 - ahead * ahead));
    const across = [a[0] * c[2] - c[0] * a[2], a[1] * c[2] - c[1] * a[2]], l = Math.hypot(...across) || 1;
    x.save(); x.translate(p.x, p.y);
    bullet.show(x, unit([across[0] / l * side, across[1] / l * side, ahead]), size, part * 12);
    x.restore();
  }

  function glow(x, px, py, r, stops) {
    const g = x.createRadialGradient(px, py, 0, px, py, r);
    stops.forEach(s => g.addColorStop(...s));
    x.fillStyle = g; x.beginPath(); x.arc(px, py, r, 0, 7); x.fill();
  }

  /**
   * The light of the shot. A camera that follows the bullet starts at the end of the barrel: there it fills the picture for a
   * moment, and covers the change from first-person.
   */
  function flash(x, L, w, h, flight, age) {
    if (age < 0 || age > 0.3) return;
    const c = L.see([0, 1, 2].map(k => flight.from[k] + flight.ahead[k] * 46)), s = Math.exp(-age / 0.045);
    x.save(); x.globalCompositeOperation = 'lighter';
    if (flight.view !== 'victim')
      glow(x, w / 2, h / 2, w * 0.75, [[0, `rgba(255,240,214,${s})`], [0.3, `rgba(255,214,160,${0.8 * s})`], [1, `rgba(255,170,96,${0.25 * s})`]]);
    else if (c[2] > 12) {
      const p = L.screen(c), r = clamp(30 * L.focal / c[2], h * 0.02, h * 0.3);
      glow(x, p.x, p.y, r, [[0, `rgba(255,244,220,${s})`], [0.25, `rgba(255,206,140,${0.6 * s})`], [1, 'rgba(255,150,60,0)']]);
    }
    x.restore();
  }

  // ---------- sounds ----------

  /** Loads the three sounds, and plays them on the flight's own clock. */
  function sounds(flight, files, volume) {
    // Sound starts with a click in a normal browser (preview)
    const Ctx = window.AudioContext || window.webkitAudioContext;
    if (!Ctx || !files || !(volume > 0)) return { start() {} };
    const ctx = new Ctx(), all = ctx.createGain(), ready = {};
    all.gain.value = volume; all.connect(ctx.destination);
    for (const [k, url] of Object.entries(files))
      ready[k] = fetch(url).then(r => { if (!r.ok) throw 0; return r.arrayBuffer(); }).then(b => ctx.decodeAudioData(b)).catch(() => null);
    addEventListener('pointerdown', () => ctx.resume());
    return {
      start(t0) {
        const shot = flight.path.findIndex(p => p) / flight.fps, hit = flight.hit / flight.fps;
        const play = (k, from, to) => ready[k].then(async b => {
          if (!b) return;
          await ctx.resume();                // in a browser this waits for a click on the page; in OBS it does not
          const now = (performance.now() - t0) / 1000;
          if (now > (to || from + b.duration)) return;
          const s = ctx.createBufferSource(), g = ctx.createGain(), wait = Math.max(0, from - now);
          s.buffer = b; s.connect(g); g.connect(all);
          if (to) {                          // the flight's sound comes and goes
            const a = ctx.currentTime + wait, z = ctx.currentTime + Math.max(0.1, to - now);
            s.loop = true;
            g.gain.setValueAtTime(0.0001, a); g.gain.linearRampToValueAtTime(1, a + Math.min(0.5, (z - a) / 2)); g.gain.setValueAtTime(1, z - 0.06); g.gain.linearRampToValueAtTime(0.0001, z + 0.02);
          }
          s.start(ctx.currentTime + wait, to ? 0 : Math.max(0, now - from));
          if (to) s.stop(ctx.currentTime + Math.max(0.1, to - now) + 0.05);
        });
        if (ready.shot) play('shot', shot);
        if (ready.flight) play('flight', shot + 0.12, hit);
        if (ready.hit) play('hit', hit);
      }
    };
  }

  // ---------- the page ----------

  /** Puts the canvas on the page and waits for the start. Asks again as long as the app has not started the flight. */
  function run(flight, options) {
    const canvas = document.createElement('canvas'), x = canvas.getContext('2d');
    canvas.style.cssText = 'position:fixed;left:0;top:0;width:100vw;height:100vh;pointer-events:none;z-index:2147483647';
    document.documentElement.appendChild(canvas);   // not in <body>: a template may hide that between clips
    const fit = () => { canvas.width = innerWidth; canvas.height = innerHeight; };
    addEventListener('resize', fit); fit();

    const mid = flight.path.map((p, i) => p && i).filter(i => i), left = pointing(lens(flight.cam[mid[mid.length >> 1]], 16, 9), flight, 1)[0] < 0;
    const names = flight.plain ? null : { to: tidy(flight.to), from: tidy(flight.player) };
    const snd = sounds(flight, options.sounds, options.volume);
    let bullet = build(names, left);
    if (!bullet.plain && bullet.test() > 40) bullet = build(names, left, true);
    let t0 = null;
    const length = flight.cam.length / flight.fps;
    const begin = elapsed => {
      if (elapsed > length * 1000) return;     // the page was loaded again after the flight
      t0 = performance.now() - elapsed; snd.start(t0); requestAnimationFrame(frame);
    };
    const frame = () => {
      const t = (performance.now() - t0) / 1000;
      draw(x, canvas.width, canvas.height, flight, bullet, t);
      if (t < length + 1.5) requestAnimationFrame(frame);
      else if (options.loop) setTimeout(() => begin(0), 800);
    };
    draw(x, canvas.width, canvas.height, flight, bullet, flight.hit / 2 / flight.fps);   // once now, so nothing is slow the first time
    x.clearRect(0, 0, canvas.width, canvas.height);
    if (options.loop) return begin(0);

    // The app answers this request at the moment the camera starts to fly
    const wait = () => fetch('/api/flight?gen=' + options.gen + (bullet.plain ? '&plain=1' : ''), { cache: 'no-store' }).then(r => r.status === 200 ? r.json() : null)
      .then(s => { if (s && s.elapsed >= 0) begin(s.elapsed); else setTimeout(wait, 50); }).catch(() => setTimeout(wait, 300));
    wait();
  }

  return { draw, build, tidy, pointing, lens, run };
});
