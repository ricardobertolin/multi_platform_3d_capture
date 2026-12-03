/* LAS8 camera-coverage viewer: minimal WebGL, no dependencies. */
(function () {
  "use strict";
  var D = window.__LAS8__;
  var G = D.geom, CFGS = D.configs, TIERS = D.tiers, DORI = D.dori;
  var TIER_ORDER = ["Identify", "Recognise", "Observe", "Detect"];

  // ---------------------------------------------------------------- mat4
  function mul(a, b) {
    var o = new Float32Array(16);
    for (var i = 0; i < 4; i++) for (var j = 0; j < 4; j++) {
      var s = 0;
      for (var k = 0; k < 4; k++) s += a[k * 4 + j] * b[i * 4 + k];
      o[i * 4 + j] = s;
    }
    return o;
  }
  function perspective(fovy, asp, near, far) {
    var f = 1 / Math.tan(fovy / 2), o = new Float32Array(16);
    o[0] = f / asp; o[5] = f; o[10] = (far + near) / (near - far);
    o[11] = -1; o[14] = 2 * far * near / (near - far);
    return o;
  }
  function lookAt(eye, ctr, up) {
    var z = norm(sub(eye, ctr)), x = norm(cross(up, z)), y = cross(z, x);
    return new Float32Array([
      x[0], y[0], z[0], 0, x[1], y[1], z[1], 0, x[2], y[2], z[2], 0,
      -dot(x, eye), -dot(y, eye), -dot(z, eye), 1]);
  }
  function sub(a, b) { return [a[0] - b[0], a[1] - b[1], a[2] - b[2]]; }
  function dot(a, b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }
  function cross(a, b) {
    return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
  }
  function norm(a) {
    var l = Math.hypot(a[0], a[1], a[2]) || 1;
    return [a[0] / l, a[1] / l, a[2] / l];
  }

  // ---------------------------------------------------------------- gl setup
  var canvas = document.getElementById("gl");
  var gl = canvas.getContext("webgl", { antialias: true, alpha: false });
  if (!gl) {
    document.getElementById("glwrap").innerHTML =
      '<p class="nogl">This browser could not start WebGL, so the 3D view is ' +
      'unavailable. The coverage figures in the panel are still accurate.</p>';
    return;
  }

  function shader(type, src) {
    var s = gl.createShader(type);
    gl.shaderSource(s, src); gl.compileShader(s);
    if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) throw gl.getShaderInfoLog(s);
    return s;
  }
  function program(vs, fs) {
    var p = gl.createProgram();
    gl.attachShader(p, shader(gl.VERTEX_SHADER, vs));
    gl.attachShader(p, shader(gl.FRAGMENT_SHADER, fs));
    gl.linkProgram(p);
    if (!gl.getProgramParameter(p, gl.LINK_STATUS)) throw gl.getProgramInfoLog(p);
    return p;
  }

  var solidP = program(
    "attribute vec3 aPos; attribute vec3 aNrm; attribute vec3 aCol;" +
    "uniform mat4 uMVP; varying vec3 vC; varying vec3 vN;" +
    "void main(){ vC=aCol; vN=aNrm; gl_Position=uMVP*vec4(aPos,1.0); }",
    "precision mediump float; varying vec3 vC; varying vec3 vN;" +
    "uniform float uAlpha; uniform float uFlat;" +
    "void main(){ vec3 L=normalize(vec3(0.45,0.85,0.3));" +
    " float d=max(dot(normalize(vN),L),0.0);" +
    " float sky=0.5+0.5*normalize(vN).y;" +
    " float s=mix(0.70+0.24*d+0.12*sky, 1.0, uFlat);" +
    " gl_FragColor=vec4(vC*s,uAlpha); }");

  var texP = program(
    "attribute vec3 aPos; attribute vec2 aUV; uniform mat4 uMVP; varying vec2 vUV;" +
    "void main(){ vUV=aUV; gl_Position=uMVP*vec4(aPos,1.0); }",
    "precision mediump float; varying vec2 vUV; uniform sampler2D uTex;" +
    "uniform float uOpacity;" +
    "void main(){ vec4 t=texture2D(uTex,vUV); if(t.a<0.5) discard;" +
    " gl_FragColor=vec4(t.rgb,uOpacity); }");

  var lineP = program(
    "attribute vec3 aPos; attribute vec3 aCol; uniform mat4 uMVP; varying vec3 vC;" +
    "void main(){ vC=aCol; gl_Position=uMVP*vec4(aPos,1.0); }",
    "precision mediump float; varying vec3 vC; uniform float uAlpha;" +
    "void main(){ gl_FragColor=vec4(vC,uAlpha); }");

  function buf(data) {
    var b = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, b);
    gl.bufferData(gl.ARRAY_BUFFER, data, gl.STATIC_DRAW);
    return b;
  }

  // ---------------------------------------------------------------- geometry
  var FACES = [
    [[0, 1, 0], [[0, 1, 0], [1, 1, 0], [1, 1, 1], [0, 1, 1]]],   // top
    [[0, 0, -1], [[0, 0, 0], [0, 1, 0], [1, 1, 0], [1, 0, 0]]],
    [[0, 0, 1], [[1, 0, 1], [1, 1, 1], [0, 1, 1], [0, 0, 1]]],
    [[-1, 0, 0], [[0, 0, 1], [0, 1, 1], [0, 1, 0], [0, 0, 0]]],
    [[1, 0, 0], [[1, 0, 0], [1, 1, 0], [1, 1, 1], [1, 0, 1]]]
  ];

  function boxMesh(boxes, colorFn, yBase, capHeight) {
    var P = [], N = [], C = [];
    boxes.forEach(function (b) {
      var x = b[0], z = b[1], w = b[2], d = b[3];
      var h = capHeight ? Math.min(b[4], capHeight) : b[4];
      var col = colorFn(b[4]);
      FACES.forEach(function (f) {
        var n = f[0], q = f[1];
        q.forEach(function (c) {
          P.push(x + c[0] * w, yBase + c[1] * h, z + c[2] * d);
          N.push(n[0], n[1], n[2]);
          C.push(col[0], col[1], col[2]);
        });
      });
    });
    return { P: new Float32Array(P), N: new Float32Array(N), C: new Float32Array(C) };
  }

  // expand quads (4 verts) into triangles (6 verts) in place
  function quadsToTris(m) {
    var n = m.P.length / 3 / 4;
    var P = new Float32Array(n * 18), N = new Float32Array(n * 18), C = new Float32Array(n * 18);
    for (var i = 0; i < n; i++) {
      var order = [0, 1, 2, 0, 2, 3];
      for (var k = 0; k < 6; k++) {
        var s = (i * 4 + order[k]) * 3, t = (i * 6 + k) * 3;
        P[t] = m.P[s]; P[t + 1] = m.P[s + 1]; P[t + 2] = m.P[s + 2];
        N[t] = m.N[s]; N[t + 1] = m.N[s + 1]; N[t + 2] = m.N[s + 2];
        C[t] = m.C[s]; C[t + 1] = m.C[s + 1]; C[t + 2] = m.C[s + 2];
      }
    }
    return { P: P, N: N, C: C, count: n * 6 };
  }

  var THEME = {};
  function readTheme() {
    var cs = getComputedStyle(document.documentElement);
    THEME.bg = hex(cs.getPropertyValue("--viewport").trim());
    THEME.equip = hex(cs.getPropertyValue("--viz-equip").trim());
    THEME.wall = hex(cs.getPropertyValue("--viz-wall").trim());
    THEME.slab = hex(cs.getPropertyValue("--viz-slab").trim());
    THEME.cam = hex(cs.getPropertyValue("--accent").trim());
  }
  function hex(h) {
    h = h.replace("#", "");
    if (h.length === 3) h = h[0] + h[0] + h[1] + h[1] + h[2] + h[2];
    return [parseInt(h.substr(0, 2), 16) / 255, parseInt(h.substr(2, 2), 16) / 255,
            parseInt(h.substr(4, 2), 16) / 255];
  }
  function shade(c, f) { return [c[0] * f, c[1] * f, c[2] * f]; }

  var meshes = {};
  function upload(m) { return { n: m.count, p: buf(m.P), nb: buf(m.N), c: buf(m.C) }; }

  function buildStatic() {
    // taller kit reads slightly darker so the massing is legible
    var equipCol = function (h) { return shade(THEME.equip, 1.14 - Math.min(h, 4) * 0.07); };
    var wallCol = function () { return THEME.wall; };
    meshes.equip = upload(quadsToTris(boxMesh(G.boxes, equipCol, 0, null)));
    meshes.equipCut = upload(quadsToTris(boxMesh(G.boxes, equipCol, 0, 1.15)));
    meshes.wall = upload(quadsToTris(boxMesh(G.walls, wallCol, 0, 2.2)));
    meshes.wallCut = upload(quadsToTris(boxMesh(G.walls, wallCol, 0, 1.15)));

    var x0 = G.origin[0], z0 = G.origin[1], sx = G.size[0], sz = G.size[1];
    meshes.slab = upload(quadsToTris(boxMesh([[x0, z0, sx, sz, 0.12]],
      function () { return THEME.slab; }, -0.12, null)));

    // textured coverage quad, 1 cm above the slab
    var y = 0.012;
    var P = new Float32Array([
      x0, y, z0, x0 + sx, y, z0, x0 + sx, y, z0 + sz,
      x0, y, z0, x0 + sx, y, z0 + sz, x0, y, z0 + sz]);
    var UV = new Float32Array([0, 1, 1, 1, 1, 0, 0, 1, 1, 0, 0, 0]);
    meshes.cover = { n: 6, p: buf(P), uv: buf(UV) };
  }

  // distance at which a ray leaves the hall rectangle, so the drawn cones stop
  // at the walls instead of shooting out through them
  function exitRoom(ox, oz, dx, dz) {
    var x0 = G.origin[0], z0 = G.origin[1];
    var x1 = x0 + G.size[0], z1 = z0 + G.size[1];
    var t = Infinity;
    if (Math.abs(dx) > 1e-6) {
      t = Math.min(t, Math.max((x0 - ox) / dx, (x1 - ox) / dx));
    }
    if (Math.abs(dz) > 1e-6) {
      t = Math.min(t, Math.max((z0 - oz) / dz, (z1 - oz) / dz));
    }
    return t;
  }

  function frustumLines(cfg, highlight) {
    var P = [], C = [];
    var dh = cfg.hCam - cfg.hTarget;
    var maxD = Math.min(cfg.ranges["Observe"], 16);
    cfg.cams.forEach(function (c, i) {
      var on = highlight < 0 || highlight === i;
      var col = on ? THEME.cam : shade(THEME.cam, 0.38);
      var o = [c.x, cfg.hCam, c.z];
      var yaw = c.yaw * Math.PI / 180, tilt = c.tilt * Math.PI / 180;
      var hh = cfg.hfov * Math.PI / 360, hv = cfg.vfov * Math.PI / 360;
      var corners = [];
      [[-1, -1], [-1, 1], [1, 1], [1, -1]].forEach(function (s) {
        var a = yaw + s[0] * hh, dep = tilt + s[1] * hv;
        var d = [Math.cos(a) * Math.cos(dep), -Math.sin(dep), Math.sin(a) * Math.cos(dep)];
        var t = d[1] < -1e-4 ? dh / -d[1] : maxD * 0.3;
        t = Math.min(t, maxD, exitRoom(o[0], o[2], d[0], d[2]));
        corners.push([o[0] + d[0] * t, cfg.hTarget + (d[1] < -1e-4 ? 0 : 0.6),
                      o[2] + d[2] * t]);
      });
      function seg(a, b) {
        P.push(a[0], a[1], a[2], b[0], b[1], b[2]);
        C.push(col[0], col[1], col[2], col[0], col[1], col[2]);
      }
      corners.forEach(function (p) { seg(o, p); });
      for (var k = 0; k < 4; k++) seg(corners[k], corners[(k + 1) % 4]);
      // short mast down to the floor so the mount point is readable
      seg(o, [c.x, 0, c.z]);
    });
    return { n: P.length / 3, p: buf(new Float32Array(P)), c: buf(new Float32Array(C)) };
  }

  function camMarkers(cfg) {
    var P = [], N = [], C = [];
    cfg.cams.forEach(function (c) {
      var s = 0.26;
      var m = boxMesh([[c.x - s, c.z - s, 2 * s, 2 * s, 2 * s]],
                      function () { return THEME.cam; }, cfg.hCam - s, null);
      P = P.concat(Array.prototype.slice.call(m.P));
      N = N.concat(Array.prototype.slice.call(m.N));
      C = C.concat(Array.prototype.slice.call(m.C));
    });
    return upload(quadsToTris({ P: new Float32Array(P), N: new Float32Array(N),
                                C: new Float32Array(C) }));
  }

  function makeTexture(b64) {
    var t = gl.createTexture();
    var img = new Image();
    img.onload = function () {
      gl.bindTexture(gl.TEXTURE_2D, t);
      gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, false);
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, img);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.NEAREST);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
      draw();
    };
    img.src = "data:image/png;base64," + b64;
    return t;
  }

  // ---------------------------------------------------------------- state
  var cx = G.origin[0] + G.size[0] / 2, cz = G.origin[1] + G.size[1] / 2;
  function home() { return { az: -2.30, el: 0.90, dist: 51, tx: cx, ty: 1.0, tz: cz }; }
  var view = home();
  var cur = 0, highlight = -1;
  var show = { walls: true, equip: true, cover: true, frusta: true, cut: false };
  var dyn = {};

  function rebuild() {
    var cfg = CFGS[cur];
    if (dyn.tex === undefined) dyn.tex = {};
    if (!dyn.tex[cfg.tag]) dyn.tex[cfg.tag] = makeTexture(cfg.tex);
    dyn.frusta = frustumLines(cfg, highlight);
    dyn.cams = camMarkers(cfg);
  }

  function bindAttr(p, name, b, size) {
    var l = gl.getAttribLocation(p, name);
    if (l < 0) return;
    gl.enableVertexAttribArray(l);
    gl.bindBuffer(gl.ARRAY_BUFFER, b);
    gl.vertexAttribPointer(l, size, gl.FLOAT, false, 0, 0);
  }

  function drawSolid(m, mvp, alpha, flat) {
    gl.useProgram(solidP);
    gl.uniformMatrix4fv(gl.getUniformLocation(solidP, "uMVP"), false, mvp);
    gl.uniform1f(gl.getUniformLocation(solidP, "uAlpha"), alpha);
    gl.uniform1f(gl.getUniformLocation(solidP, "uFlat"), flat || 0);
    bindAttr(solidP, "aPos", m.p, 3);
    bindAttr(solidP, "aNrm", m.nb, 3);
    bindAttr(solidP, "aCol", m.c, 3);
    gl.drawArrays(gl.TRIANGLES, 0, m.n);
  }

  function draw() {
    var dpr = Math.min(window.devicePixelRatio || 1, 2);
    var w = canvas.clientWidth, h = canvas.clientHeight;
    if (canvas.width !== w * dpr || canvas.height !== h * dpr) {
      canvas.width = w * dpr; canvas.height = h * dpr;
    }
    gl.viewport(0, 0, canvas.width, canvas.height);
    gl.clearColor(THEME.bg[0], THEME.bg[1], THEME.bg[2], 1);
    gl.enable(gl.DEPTH_TEST);
    gl.enable(gl.CULL_FACE);
    gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);

    var ce = Math.cos(view.el), se = Math.sin(view.el);
    var eye = [view.tx + view.dist * ce * Math.cos(view.az),
               view.ty + view.dist * se,
               view.tz + view.dist * ce * Math.sin(view.az)];
    var mvp = mul(perspective(0.72, w / h, 0.5, 400),
                  lookAt(eye, [view.tx, view.ty, view.tz], [0, 1, 0]));

    drawSolid(meshes.slab, mvp, 1);
    if (show.walls) drawSolid(show.cut ? meshes.wallCut : meshes.wall, mvp, 1);
    if (show.equip) drawSolid(show.cut ? meshes.equipCut : meshes.equip, mvp, 1);

    if (show.cover) {
      gl.useProgram(texP);
      gl.disable(gl.CULL_FACE);
      gl.uniformMatrix4fv(gl.getUniformLocation(texP, "uMVP"), false, mvp);
      gl.uniform1f(gl.getUniformLocation(texP, "uOpacity"), 0.92);
      gl.activeTexture(gl.TEXTURE0);
      gl.bindTexture(gl.TEXTURE_2D, dyn.tex[CFGS[cur].tag]);
      gl.uniform1i(gl.getUniformLocation(texP, "uTex"), 0);
      bindAttr(texP, "aPos", meshes.cover.p, 3);
      bindAttr(texP, "aUV", meshes.cover.uv, 2);
      gl.drawArrays(gl.TRIANGLES, 0, meshes.cover.n);
      gl.enable(gl.CULL_FACE);
    }

    drawSolid(dyn.cams, mvp, 1, 0.65);

    if (show.frusta) {
      gl.useProgram(lineP);
      gl.enable(gl.BLEND);
      gl.blendFunc(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA);
      gl.uniformMatrix4fv(gl.getUniformLocation(lineP, "uMVP"), false, mvp);
      gl.uniform1f(gl.getUniformLocation(lineP, "uAlpha"), 0.85);
      bindAttr(lineP, "aPos", dyn.frusta.p, 3);
      bindAttr(lineP, "aCol", dyn.frusta.c, 3);
      gl.drawArrays(gl.LINES, 0, dyn.frusta.n);
      gl.disable(gl.BLEND);
    }
  }

  // ---------------------------------------------------------------- input
  var drag = null;
  canvas.addEventListener("pointerdown", function (e) {
    drag = { x: e.clientX, y: e.clientY, pan: e.shiftKey || e.button === 2 };
    canvas.setPointerCapture(e.pointerId);
  });
  canvas.addEventListener("pointermove", function (e) {
    if (!drag) return;
    var dx = e.clientX - drag.x, dy = e.clientY - drag.y;
    drag.x = e.clientX; drag.y = e.clientY;
    if (drag.pan) {
      var s = view.dist * 0.0016;
      var ca = Math.cos(view.az), sa = Math.sin(view.az);
      view.tx += (sa * dx + ca * dy * 0.6) * s;
      view.tz += (-ca * dx + sa * dy * 0.6) * s;
    } else {
      view.az += dx * 0.008;
      view.el = Math.max(0.06, Math.min(1.5, view.el + dy * 0.006));
    }
    draw();
  });
  window.addEventListener("pointerup", function () { drag = null; });
  canvas.addEventListener("contextmenu", function (e) { e.preventDefault(); });
  canvas.addEventListener("wheel", function (e) {
    e.preventDefault();
    view.dist = Math.max(8, Math.min(110, view.dist * (1 + Math.sign(e.deltaY) * 0.12)));
    draw();
  }, { passive: false });

  // ---------------------------------------------------------------- panel
  function fmt(v) { return v.toFixed(1); }
  function pct(v) { return (100 * v / G.floorArea).toFixed(1); }

  function renderPanel() {
    var cfg = CFGS[cur], s = cfg.stats;
    document.getElementById("verdictNum").textContent = pct(s.geom) + "%";
    document.getElementById("verdictSub").textContent =
      cfg.nCams + " cameras reach " + fmt(s.geom) + " of the " + fmt(G.floorArea) +
      " m² of walkable floor. Line of sight only — see the quality table for " +
      "what each camera can actually resolve there.";
    var blind = document.getElementById("blind");
    blind.textContent = fmt(s.blind) + " m² blind (" + pct(s.blind) + "%)";

    var rows = TIER_ORDER.map(function (name) {
      var v = s[name];
      return '<tr><td><span class="sw" style="background:' + tierCss(name) + '"></span>' +
        name + '</td><td class="num">&ge;' + DORI[name] + '</td>' +
        '<td class="num">' + cfg.ranges[name].toFixed(1) + ' m</td>' +
        '<td class="num">' + fmt(v) + '</td>' +
        '<td class="num strong">' + pct(v) + '%</td></tr>';
    }).join("");
    rows += '<tr class="sep"><td><span class="sw" style="background:' +
      rgbCss(TIERS[0]) + '"></span>No view</td><td class="num">&mdash;</td>' +
      '<td class="num">&mdash;</td><td class="num">' + fmt(s.blind) + '</td>' +
      '<td class="num strong">' + pct(s.blind) + '%</td></tr>';
    document.getElementById("tierRows").innerHTML = rows;

    document.getElementById("overlap").innerHTML =
      '<div><dt>Seen by 2+ cameras</dt><dd>' + fmt(s.multi2) + ' m² &middot; ' +
      pct(s.multi2) + '%</dd></div>' +
      '<div><dt>Seen by 3+ cameras</dt><dd>' + fmt(s.multi3) + ' m² &middot; ' +
      pct(s.multi3) + '%</dd></div>';

    document.getElementById("specs").innerHTML =
      '<div><dt>Lens / mode</dt><dd>' + cfg.lens + '</dd></div>' +
      '<div class="wide"><dt>Layout</dt><dd>' + cfg.layout + '</dd></div>' +
      '<div class="wide"><dt>Capture</dt><dd>' + cfg.note + '</dd></div>' +
      '<div><dt>Horizontal FOV</dt><dd>' + cfg.hfov + '&deg; &times; ' + cfg.vfov +
      '&deg; V</dd></div>' +
      '<div><dt>Mount height</dt><dd>' + cfg.hCam.toFixed(1) + ' m above floor</dd></div>' +
      '<div><dt>Target plane</dt><dd>' + cfg.hTarget.toFixed(1) + ' m (torso)</dd></div>';

    var named = cfg.cams.some(function (c) { return c.name; });
    document.getElementById("camPos").textContent = named ? "Position" : "#";
    document.getElementById("camRows").innerHTML = cfg.cams.map(function (c, i) {
      return '<tr data-i="' + i + '"><td>' + (named ? c.name : (i + 1)) + '</td>' +
        '<td class="num">' + c.x.toFixed(1) + '</td>' +
        '<td class="num">' + c.z.toFixed(1) + '</td>' +
        '<td class="num">' + c.yaw.toFixed(0) + '&deg;</td>' +
        '<td class="num">' + c.tilt.toFixed(0) + '&deg;</td></tr>';
    }).join("");
    Array.prototype.forEach.call(
      document.querySelectorAll("#camRows tr"), function (tr) {
        tr.addEventListener("mouseenter", function () {
          highlight = +tr.dataset.i; rebuild(); draw();
        });
        tr.addEventListener("mouseleave", function () {
          highlight = -1; rebuild(); draw();
        });
      });
  }
  // ------------------------------------------------- coverage-vs-count chart
  function buildCurve() {
    var host = document.getElementById("curve");
    if (!D.curve || !D.curve.length) { host.closest("section").remove(); return; }
    var data = D.curve;
    var W = 340, H = 186, M = { t: 14, r: 16, b: 26, l: 34 };
    var iw = W - M.l - M.r, ih = H - M.t - M.b;
    var xs = data.map(function (d) { return d.n; });
    var xmin = Math.min.apply(null, xs), xmax = Math.max.apply(null, xs);
    function X(n) { return M.l + (n - xmin) / (xmax - xmin) * iw; }
    function Y(v) { return M.t + (1 - v / 100) * ih; }

    var line = data.map(function (d, i) {
      return (i ? "L" : "M") + X(d.n).toFixed(1) + " " + Y(d.geom).toFixed(1);
    }).join(" ");
    var area = line + " L" + X(xmax).toFixed(1) + " " + Y(0).toFixed(1) +
               " L" + X(xmin).toFixed(1) + " " + Y(0).toFixed(1) + " Z";

    var grid = [0, 25, 50, 75, 100].map(function (v) {
      return '<line class="grid" x1="' + M.l + '" x2="' + (W - M.r) +
        '" y1="' + Y(v) + '" y2="' + Y(v) + '"/>' +
        (v % 50 === 0 ? '<text class="ax" x="' + (M.l - 6) + '" y="' + (Y(v) + 3.5) +
          '" text-anchor="end">' + v + '</text>' : '');
    }).join("");
    var xticks = data.filter(function (d) { return [2, 8, 16, 24].indexOf(d.n) >= 0; })
      .map(function (d) {
        return '<text class="ax" x="' + X(d.n) + '" y="' + (H - 8) +
          '" text-anchor="middle">' + d.n + '</text>';
      }).join("");

    var eight = data.filter(function (d) { return d.n === 8; })[0];
    var mark = "";
    if (eight) {
      mark = '<line class="mk" x1="' + X(8) + '" x2="' + X(8) + '" y1="' + Y(eight.geom) +
        '" y2="' + Y(0) + '"/>' +
        '<circle class="pt" cx="' + X(8) + '" cy="' + Y(eight.geom) + '" r="5"/>' +
        '<text class="lbl" x="' + (X(8) + 9) + '" y="' + (Y(eight.geom) - 7) + '">' +
        eight.geom.toFixed(0) + '% at 8</text>';
    }

    host.innerHTML =
      '<svg viewBox="0 0 ' + W + ' ' + H + '" role="img" aria-label="Floor with ' +
      'line of sight versus number of cameras">' +
      '<title>Share of floor with a line of sight, by camera count</title>' +
      grid + xticks +
      '<path class="area" d="' + area + '"/>' +
      '<path class="ln" d="' + line + '"/>' + mark +
      data.map(function (d) {
        return '<circle class="dot" cx="' + X(d.n) + '" cy="' + Y(d.geom) +
          '" r="3"><title>' + d.n + ' cameras: ' + d.geom.toFixed(1) +
          '% line of sight, ' + d.Recognise.toFixed(1) + '% at recognition quality' +
          '</title></circle>';
      }).join("") + '</svg>';
  }

  function rgbCss(c) { return "rgb(" + c[0] + "," + c[1] + "," + c[2] + ")"; }
  function tierCss(name) {
    var i = { Detect: 1, Observe: 2, Recognise: 3, Identify: 4 }[name];
    return rgbCss(TIERS[i]);
  }

  function buildConfigTabs() {
    var el = document.getElementById("cfgTabs");
    el.innerHTML = CFGS.map(function (c, i) {
      return '<button type="button" role="tab" aria-selected="' + (i === cur) + '" ' +
        'data-i="' + i + '"><span class="ct-l">' + (c.label || c.lens) + '</span>' +
        '<span class="ct-h">' + c.nCams + '&times; ' + c.lens +
        ' &middot; ' + c.hCam.toFixed(1) + ' m</span>' +
        '<span class="ct-v">' + pct(c.stats.geom) + '%</span></button>';
    }).join("");
    Array.prototype.forEach.call(el.querySelectorAll("button"), function (b) {
      b.addEventListener("click", function () {
        cur = +b.dataset.i;
        Array.prototype.forEach.call(el.querySelectorAll("button"), function (o) {
          o.setAttribute("aria-selected", o === b);
        });
        rebuild(); renderPanel(); draw();
      });
    });
  }

  Array.prototype.forEach.call(document.querySelectorAll("[data-toggle]"),
    function (inp) {
      inp.addEventListener("change", function () {
        show[inp.dataset.toggle] = inp.checked;
        draw();
      });
    });
  document.getElementById("resetView").addEventListener("click", function () {
    view = home(); draw();
  });
  document.getElementById("topView").addEventListener("click", function () {
    view = { az: -1.5708, el: 1.49, dist: 46, tx: cx, ty: 1.0, tz: cz };
    draw();
  });

  var mq = window.matchMedia("(prefers-color-scheme: dark)");
  function refreshTheme() { readTheme(); buildStatic(); rebuild(); draw(); }
  mq.addEventListener("change", refreshTheme);
  new MutationObserver(refreshTheme).observe(document.documentElement,
    { attributes: true, attributeFilter: ["data-theme"] });
  window.addEventListener("resize", draw);

  readTheme();
  buildStatic();
  rebuild();
  buildConfigTabs();
  buildCurve();
  renderPanel();
  draw();
})();
