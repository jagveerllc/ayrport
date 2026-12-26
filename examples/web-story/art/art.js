// SPDX-License-Identifier: Apache-2.0
// The four paintings share a 1536 × 1024 coordinate system. All movement is
// independent light, weather and water detail, leaving the painting intact.
(() => {
  'use strict';

  const W = 1536, H = 1024, TAU = Math.PI * 2;
  const plates = {
    logbook:  { src:'art/logbook.webp',  focus:1030, mobileWidth:820, y:0.55 },
    signal:   { src:'art/signal.webp',   focus:995,  mobileWidth:680, y:0.08 },
    window:   { src:'art/window.webp',   focus:897,  mobileWidth:680, y:0.36 },
    postcard: { src:'art/postcard.webp', focus:925,  mobileWidth:1060, y:0.34 }
  };
  const clamp = (n, min, max) => Math.max(min, Math.min(max, n));
  // Fixed seeds keep droplets and stars in place across pauses and redraws.
  const seeds = Array.from({ length:190 }, (_, i) => {
    const f = n => (Math.sin((i + 1) * n) * 1257.123) % 1 + 1;
    return [f(9), f(45), f(78), f(126)].map(n => n % 1);
  });

  function frame(plate, id, width, height) {
    const { focus, mobileWidth, y } = plates[id];
    // Reserve space for the text on the left in landscape, below in portrait.
    const wide = width > height;
    // Keep both drawings on the card visible on squarer tablets.
    const maxWidth = id === 'postcard' ? width * .98 : Infinity;
    const scale = wide
      ? Math.min(maxWidth / W, Math.max(width * .84 / W, height / H))
      : Math.max(width / W, Math.min(height * .77 / H, width / mobileWidth));
    const w = W * scale, h = H * scale;
    const center = width * (wide ? .69 : .5) - focus * scale;
    const lampEdge = id === 'logbook' && wide ? width * .87 - 1312 * scale : Infinity;
    const x = Math.max(width - w, Math.min(center, lampEdge));
    const top = wide ? (height - h) * (h < height ? .65 : y) : 0;
    const verticalFade = wide && h < height - 1;
    plate.parentElement.style.maskImage = verticalFade
      ? `linear-gradient(transparent ${top}px, black ${top + h*.12}px, black ${top + h*.8}px, transparent ${top + h}px)`
      : 'none';
    Object.assign(plate.style, {
      width:w + 'px', height:h + 'px', left:x + 'px', top:top + 'px',
      maskImage:wide
        ? 'linear-gradient(to right, transparent, black 27%)'
        : 'linear-gradient(to bottom, black 70%, transparent)'
    });
  }

  function glow(ctx, x, y, radius, color, opacity) {
    const gradient = ctx.createRadialGradient(x,y,0,x,y,radius);
    gradient.addColorStop(0, color);
    gradient.addColorStop(1, 'transparent');
    ctx.globalAlpha = opacity;
    ctx.fillStyle = gradient;
    ctx.fillRect(x-radius, y-radius, 2*radius, 2*radius);
    ctx.globalAlpha = 1;
  }

  function glint(ctx, x, y, r, opacity) {
    ctx.globalAlpha = opacity;
    ctx.fillStyle = '#fffae2';
    ctx.beginPath();
    ctx.moveTo(x,y-r);
    ctx.quadraticCurveTo(x,y,x+r*.67,y);
    ctx.quadraticCurveTo(x,y,x,y+r);
    ctx.quadraticCurveTo(x,y,x-r*.67,y);
    ctx.quadraticCurveTo(x,y,x,y-r);
    ctx.fill();
    ctx.globalAlpha = 1;
  }

  function signal(ctx, t, still) {
    // The rotating lantern sweeps a band of light up from the waves to
    // the village and out to sea. The hillside response persists between passes.
    const phase = Math.cos(t * .56);
    ctx.save();
    ctx.translate(1157, 169);
    ctx.rotate(-.22 - phase * .24);
    ctx.globalCompositeOperation = 'screen';
    const beam = ctx.createLinearGradient(0, 0, -1330, 0);
    beam.addColorStop(0, '#ffe7ac');
    beam.addColorStop(.26, '#fac76ba8');
    beam.addColorStop(.61, '#ffe18657');
    beam.addColorStop(1, '#ffe18600');
    ctx.fillStyle = beam;
    for (const spread of [210, 165, 145, 123, 118, 68, 40]) {
      ctx.globalAlpha = (.09 + .065 * phase) * (spread === 118 ? 1.6 : 1);
      ctx.beginPath();
      ctx.moveTo(1, -10);
      ctx.lineTo(-1330, -spread);
      ctx.lineTo(-1330, spread);
      ctx.lineTo(1, 10);
      ctx.fill();
    }
    ctx.restore();
    glow(ctx, 1157, 169, 119, '#ffba49', .46 + phase * .16);
    glint(ctx, 1157, 169, 32 + 12 * phase, .8);
    const answer = still ? 1 : clamp((t - 2) / 2, 0, 1);
    glow(ctx, 847, 312, 41, '#5be4ff', answer * (.84 + .15 * Math.sin(t * 2)));
    ctx.globalAlpha = answer;
    ctx.fillStyle = '#d7feff';
    ctx.fillRect(844, 308, 7, 9);
    glint(ctx, 847, 312, 15, answer);
    // Traces of light break into shimmer as they follow each crest,
    // confined to the harbour and a second narrow patch under the moon.
    ctx.lineWidth = 1.6;
    for (const [i, [x,y,s,p]] of seeds.entries()) {
      const wave = t * (1.5 + p) + s * TAU;
      const sx = (i % 2 ? 411 : 666) + (x - .5) * (86 + y * 120) + Math.sin(wave) * 9;
      const sy = 704 + y * 165 + Math.sin(wave) * 2;
      if (sx > 550 && sy > 848 - .48 * (sx - 550)) continue;
      ctx.strokeStyle = i % 2 ? '#ffedcb' : '#f9b654';
      ctx.globalAlpha = (.25 + .24 * Math.cos(wave)) * (1 - y);
      ctx.beginPath();
      ctx.moveTo(sx, sy);
      ctx.lineTo(sx + 3 + p * 15, sy - 1.6);
      ctx.stroke();
    }
    ctx.globalAlpha = 1;
  }

  function weather(ctx, t, id) {
    ctx.save();
    if (id === 'logbook') {
      // Stop the rain at the brass frame of the keeper's window.
      ctx.beginPath();
      ctx.moveTo(264,0); ctx.lineTo(1218,0); ctx.lineTo(1180,454); ctx.lineTo(250,503);
      ctx.closePath();
      ctx.clip();
    }
    const height = id === 'logbook' ? 520 : H;
    ctx.strokeStyle = '#ccedf7';
    ctx.lineWidth = 1.3;
    for (const [x, y, speed, depth] of seeds) {
      const drop = (y * height + t * (440 + speed * 490)) % (height + 80) - 40;
      const along = (x * W + W - drop * .36) % W;
      const len = 9 + depth * 27;
      ctx.globalAlpha = .035 + .175 * depth;
      ctx.beginPath();
      ctx.moveTo(along, drop);
      ctx.lineTo(along + len * .36, drop - len);
      ctx.stroke();
    }
    ctx.restore();
  }

  function paint(ctx, id, t, still) {
    ctx.clearRect(0,0,W,H);
    ctx.save();
    ctx.globalCompositeOperation = 'screen';
    if (id === 'signal') signal(ctx,t,still);
    if (id === 'window') {
      glow(ctx, 895, 392, 146, '#4adbf5', .38 + .09 * Math.sin(t * 1.65));
      glint(ctx, 883, 378, 19 + Math.sin(t) * 3, .75);
    }
    if (id === 'logbook') {
      const flame = .05 * Math.sin(t * 3.8) + .02 * Math.sin(t * 6.7);
      glow(ctx, 1312, 346, 200, '#ffab44', .39 + flame);
      glow(ctx, 1095, 621, 406, '#ffb143', .20 + flame);
      glint(ctx, 1259, 278, 21, .49 + .17 * Math.sin(t * 2.1));
    }
    if (id === 'postcard') {
      for (const [i, [x,y]] of [[601,225],[788,368],[840,181],[977,234],[1154,354],[1008,583]].entries()) {
        const light = .5 + .5 * Math.sin(t * 1.9 - i * .85);
        glow(ctx,x,y,37,'#ffc658',.36 * light);
        glint(ctx,x,y,13 * light,.7);
      }
      glow(ctx, 662,310,65,'#ffdc61',.38 + .13 * Math.sin(t));
      glow(ctx,1190,472,76,'#63d7ff',.48 + .21 * Math.sin(t - 1));
    } else if (!still) weather(ctx,t,id);
    ctx.restore();
  }

  function mist(ctx, image) {
    // A low-resolution underpainting diffuses light through the glass.
    const diffuser = document.createElement('canvas');
    diffuser.width = 32; diffuser.height = 21;
    const surface = diffuser.getContext('2d');
    surface.imageSmoothingQuality = 'high';
    surface.drawImage(image, 0, 0, diffuser.width, diffuser.height);
    ctx.globalAlpha = .92;
    ctx.drawImage(diffuser, 0, 0, W, H);
    ctx.globalAlpha = 1;
    ctx.fillStyle = '#98cbdb33';
    ctx.fillRect(0,0,W,H);
    glow(ctx,896,380,289,'#addde1',.38);
    for (const [dx,dy,r,p] of seeds) {
      const x = dx * W, y = dy * H, radius = 1.3 + r * r * 7;
      ctx.fillStyle = '#01162742';
      ctx.beginPath();
      ctx.ellipse(x, y, radius, radius * 1.38, .14, 0, TAU);
      ctx.fill();
      ctx.lineWidth = 1.8;
      ctx.strokeStyle = '#dcf8ffaa';
      ctx.beginPath();
      ctx.arc(x, y + radius * .21, radius * .84, .3, 1.9);
      ctx.stroke();
      if (p < .12) {
        ctx.strokeStyle = '#d9eef532';
        ctx.lineWidth = radius;
        ctx.beginPath();
        ctx.moveTo(x,y);
        ctx.quadraticCurveTo(x+6, y-55, x+5, y-110);
        ctx.stroke();
      }
    }
  }

  function canvas(plate, name, pixels) {
    const node = document.createElement('canvas');
    node.className = name;
    node.width = pixels;
    node.height = pixels * H / W;
    plate.append(node);
    const ctx = node.getContext('2d');
    ctx.scale(pixels / W, pixels / W);
    return ctx;
  }

  function mount(container, scene, options = {}) {
    const id = scene.id;
    if (!Object.hasOwn(plates,id)) return;
    const view = document.createElement('div');
    view.className = 'wren-view';
    const plate = document.createElement('div');
    plate.className = 'wren-plate';
    const image = new Image();
    image.alt = '';
    image.draggable = false;
    plate.append(image);
    view.append(plate);
    container.append(view);
    const fx = canvas(plate,'wren-light',960);
    const fog = id === 'window' ? canvas(plate,'wren-glass',1200) : null;
    let {paused, reducedMotion, revealed} = options;
    let frameId = 0, elapsed = 0, previous = 0, disposed = false;
    let finger = null;
    const resize = () => frame(plate,id,view.clientWidth,view.clientHeight);
    const observer = new ResizeObserver(resize);
    observer.observe(view);
    resize();

    function reveal() {
      revealed = true;
      if (fog) fog.canvas.dataset.clear = '';
    }

    function wipe(event) {
      if (paused || revealed || finger?.id !== event.pointerId) return;
      const bounds = fog.canvas.getBoundingClientRect();
      const x = W * (event.clientX - bounds.left) / bounds.width;
      const y = H * (event.clientY - bounds.top) / bounds.height;
      const distance = Math.hypot(x - finger.x,y - finger.y);
      const steps = Math.max(1,Math.ceil(distance / 36));
      fog.save();
      fog.globalCompositeOperation = 'destination-out';
      for (let i = 1; i <= steps; i++) {
        const cx = finger.x + (x - finger.x) * i / steps;
        const cy = finger.y + (y - finger.y) * i / steps;
        glow(fog,cx,cy,135,'black',1);
      }
      fog.restore();
      finger.distance += distance;
      finger.x = x; finger.y = y;
      if (finger.distance >= 105 || Math.hypot(x - 896, y - 390) < 76) {
        reveal();
        options.onReveal?.();
      }
    }

    if (fog) {
      if (revealed) reveal();
      fog.canvas.onpointerdown = event => {
        if (paused || revealed || !event.isPrimary || event.button !== 0) return;
        fog.canvas.setPointerCapture(event.pointerId);
        const bounds = fog.canvas.getBoundingClientRect();
        finger = {
          id:event.pointerId, distance:0,
          x:W * (event.clientX - bounds.left) / bounds.width,
          y:H * (event.clientY - bounds.top) / bounds.height
        };
        wipe(event);
      };
      fog.canvas.onpointermove = wipe;
      fog.canvas.onlostpointercapture = () => { finger = null; };
    }

    function tick(now) {
      const delta = now - previous;
      if (delta >= 1000 / 30 - 1) {
        elapsed += Math.min(100,delta) / 1000;
        previous = now;
        paint(fx,id,elapsed,false);
      }
      frameId = requestAnimationFrame(tick);
    }

    function update() {
      cancelAnimationFrame(frameId);
      plate.toggleAttribute('data-motion', !reducedMotion);
      if (disposed || !plate.hasAttribute('data-mounted')) return;
      paint(fx,id,elapsed,reducedMotion);
      if (paused || reducedMotion || document.hidden) return;
      previous = performance.now();
      frameId = requestAnimationFrame(tick);
    }

    document.addEventListener('visibilitychange', update);
    image.onload = () => {
      if (disposed) return;
      if (fog && !revealed) mist(fog,image);
      plate.dataset.mounted = '';
      update();
    };
    image.src = plates[id].src;
    update();
    return {
      reveal,
      setPaused(value) { paused = value; update(); },
      setReducedMotion(value) { reducedMotion = value; update(); },
      destroy() {
        disposed = true;
        image.onload = null;
        observer.disconnect();
        cancelAnimationFrame(frameId);
        document.removeEventListener('visibilitychange', update);
        view.remove();
      }
    };
  }
  globalThis.StoryArt = { mount };
})();
