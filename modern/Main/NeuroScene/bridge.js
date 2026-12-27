// SPDX-License-Identifier: MPL-2.0
// Only the bundled local player runs here. SceneScript and remote assets stay disabled.
'use strict';

const host = window.chrome.webview;
const scene = document.getElementById('scene');
const slots = new Map();
let player, gl;
let width, height, sequence = 0;
let x = 0.5, y = 0.5;
let paused = false, stopped = false, fps = 30, nextFrame = 0, request = 0;

function stop() {
    stopped = true;
    cancelAnimationFrame(request);
    player?.destroy({ releasePkgCache: true });
    for (const slot of slots.values()) host.releaseBuffer(slot.pixels.buffer);
    slots.clear();
}

function fail(error) {
    if (stopped) return;
    host.postMessage({ type: 'error', message: String(error?.message ?? error).slice(0, 512) });
    stop();
}

// Read directly into the shared slot. WPF flips rows and swaps red/blue
// during its one required back-buffer copy, without another full-size image.
function copyFrame(destination) {
    if (gl.isContextLost() || gl.drawingBufferWidth !== width || gl.drawingBufferHeight !== height)
        throw new Error('The scene drawing buffer is unavailable or has changed size.');
    const previous = gl.getParameter(gl.READ_FRAMEBUFFER_BINDING);
    if (previous) gl.bindFramebuffer(gl.READ_FRAMEBUFFER, null);
    try {
        gl.readPixels(0, 0, width, height, gl.RGBA, gl.UNSIGNED_BYTE, destination);
    } finally {
        if (previous) gl.bindFramebuffer(gl.READ_FRAMEBUFFER, previous);
    }
}

// The player can signal its first draw with all sprite layers but before the
// 4848x2476 video reaches the GPU. Leave the poster visible for one additional
// composited frame, so the host samples the real background for its palette.
let firstDrawAt, videoReadyAt;
function waitingForVideo(now) {
    firstDrawAt ??= now;
    if (now - firstDrawAt >= 2000) return false;
    if (videoReadyAt === undefined) {
        const playing = Array.from(document.querySelectorAll('video')).find(video =>
            video.readyState >= HTMLMediaElement.HAVE_CURRENT_DATA && video.currentTime > 0);
        if (!playing) return true;
        host.postMessage({ type: 'video', width: playing.videoWidth, height: playing.videoHeight });
        videoReadyAt = now;
    }
    return now - videoReadyAt < 1000 / fps;
}

function draw(now) {
    if (stopped || paused) return;
    request = requestAnimationFrame(draw);
    if (now + 0.5 < nextFrame || (!sequence && waitingForVideo(now))) return;
    // A slot belongs to WPF from postMessage until its matching release. Drop
    // frames instead of blocking the renderer when the UI thread is busy.
    for (const [id, slot] of slots) {
        if (slot.busy) continue;
        try {
            copyFrame(slot.pixels);
            slot.busy = true;
            const interval = 1000 / fps;
            if (now - nextFrame >= interval) nextFrame = now;
            nextFrame += interval;
            host.postMessage({ type: 'frame', id, width, height, seq: ++sequence, x, y });
        } catch (error) {
            fail(error);
        }
        return;
    }
}

async function start() {
    const [meta, pkg] = await Promise.all([fetch('./project.json'), fetch('./scene.pkg')]);
    if (!meta.ok || !pkg.ok) throw new Error('Local scene files are unavailable.');
    const project = await meta.json();
    if (project.type !== 'scene') throw new Error('Expected a Wallpaper Engine scene.');
    const source = WebWallGL.fileSource(new File([await pkg.blob()], 'scene.pkg'), project);
    if (stopped) return;
    player = await WebWallGL.mount(scene, {
        source, fps, renderDpr: 1, autoQuality: false, volume: 0,
        scriptTrust: 'off', localAssets: 'off', autoRecover: false, onError: fail
    });
    if (stopped) {
        player.destroy({ releasePkgCache: true });
        return;
    }
    gl = player.canvas.getContext('webgl2');
    if (!gl?.getContextAttributes()?.preserveDrawingBuffer)
        throw new Error('The scene requires a persistent WebGL2 canvas.');
    player.pushPointer(x, y);
    player.setFps(fps);
    host.postMessage({ type: 'info', message: 'WebWallGL ready ' + width + 'x' + height });
    if (paused) player.pause();
    else request = requestAnimationFrame(draw);
}

host.addEventListener('sharedbufferreceived', event => {
    try {
        const { id, width: w, height: h } = event.additionalData;
        const buffer = event.getBuffer();
        if (stopped || slots.has(id) || buffer.byteLength !== w * h * 4 ||
            (slots.size && (w !== width || h !== height))) {
            host.releaseBuffer(buffer);
            throw new Error('Invalid scene output buffer.');
        }
        slots.set(id, { pixels: new Uint8Array(buffer), busy: false });
        if (slots.size === 1) {
            width = w;
            height = h;
            scene.style.width = width + 'px';
            scene.style.height = height + 'px';
            start().catch(fail);
        }
    } catch (error) {
        fail(error);
    }
});

host.addEventListener('message', ({ data }) => {
    if (stopped) return;
    switch (data.type) {
        case 'release':
            if (slots.has(data.id)) slots.get(data.id).busy = false;
            break;
        case 'pointer':
            if (!Number.isFinite(data.x) || !Number.isFinite(data.y)) break;
            x = Math.min(1, Math.max(0, data.x));
            y = Math.min(1, Math.max(0, data.y));
            player?.pushPointer(x, y);
            break;
        case 'fps':
            if (!Number.isFinite(data.fps)) break;
            fps = Math.min(30, Math.max(1, data.fps));
            player?.setFps(fps);
            nextFrame = 0;
            break;
        case 'pause':
            paused = true;
            cancelAnimationFrame(request);
            player?.pause();
            break;
        case 'resume':
            if (!paused) break;
            paused = false;
            if (!player) break;
            player.resume();
            nextFrame = 0;
            request = requestAnimationFrame(draw);
            break;
        case 'dispose':
            stop();
            break;
    }
});
window.addEventListener('pagehide', stop, { once: true });
host.postMessage({ type: 'ready' });
