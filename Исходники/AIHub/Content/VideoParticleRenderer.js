/* Effekseer controls the simulation. The host supplies only validated preset values. */
const canvas = document.querySelector("canvas");
const post = (message) => window.chrome.webview.postMessage(message);
const runtime = "/runtime/";

async function render(request) {
    const { width, height, fps, frames, parts, color, speed } = request;
    canvas.width = width;
    canvas.height = height;
    const gl = canvas.getContext("webgl2", { alpha: true, premultipliedAlpha: true, preserveDrawingBuffer: true });
    if (!gl) throw new Error("WebGL2 unavailable");
    canvas.addEventListener("webglcontextlost", () => post({ error: "WebGL2 context lost" }), { once: true });
    await new Promise((ok, fail) => effekseer.initRuntime(runtime + "effekseer.wasm", ok, fail));
    const context = effekseer.createContext();
    context.init(gl, { enablePremultipliedAlpha: true });
    context.setProjectionPerspective(35, width / height, 1, 100);
    context.setCameraLookAt(0, 0, 24, 0, 0, 0, 0, 1, 0);

    const rgb = color.slice(1).match(/../g).map(value => parseInt(value, 16));
    const active = [];
    for (const [part, z, seed] of [["smoke", -.5, 71], ["sparks", 0, 473918], ["flash", .5, 57]]) {
        if (!parts.includes(part)) continue;
        const path = "/presets/" + part + ".efk";
        const effect = await new Promise((ok, fail) => {
            const loaded = context.loadEffect(path, 1, () => ok(loaded),
                (message, file) => fail(new Error(message + " " + file)));
        });
        const handle = context.play(effect, 0, 0, z);
        handle.setRandomSeed(seed);
        active.push({ part, handle });
    }

    let peak = 0;
    let peakIntensity = 0;
    let hasEffect = false;
    let hasTransparency = false;
    const rgba = new Uint8Array(width * height * 4);
    const rendererInfo = gl.getExtension("WEBGL_debug_renderer_info");
    const renderer = rendererInfo ? gl.getParameter(rendererInfo.UNMASKED_RENDERER_WEBGL) : gl.getParameter(gl.RENDERER);
    const flash = active.find(effect => effect.part === "flash");
    const otherEffects = active.filter(effect => effect !== flash);
    for (let index = 0; index < frames; index++) {
        const fade = Math.max(0, Math.min(1, (frames - index) / Math.max(1, fps * .12)));
        for (const effect of active) effect.handle.setAllColor(...rgb, Math.round(255 * fade));
        context.update(60 * speed / fps);
        gl.viewport(0, 0, width, height);
        gl.clearColor(0, 0, 0, 0);
        function draw() {
            gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
            context.draw();
            gl.readPixels(0, 0, width, height, gl.RGBA, gl.UNSIGNED_BYTE, rgba);
        }
        function measure() {
            let intensity = 0;
            for (let i = 0; i < rgba.length; i += 4) {
                if (rgba[i + 3] === 0) hasTransparency = true;
                intensity += Math.max(rgba[i], rgba[i + 1], rgba[i + 2]);
            }
            return intensity;
        }
        let intensity = 0;
        if (flash && index / fps * speed < .35) {
            for (const effect of otherEffects) effect.handle.setShown(false);
            draw();
            intensity = measure();
            for (const effect of otherEffects) effect.handle.setShown(true);
        }
        draw();
        const combined = measure();
        if (combined > 0) hasEffect = true;
        if (!flash) intensity = combined;
        if (intensity > peakIntensity) {
            peakIntensity = intensity;
            peak = index;
        }

        const data = canvas.toDataURL("image/png").split(",")[1];
        // Acknowledge each frame before sending the next one to bound the pending payload.
        await new Promise((ok) => {
            function ack(event) {
                if (event.data !== index) return;
                window.chrome.webview.removeEventListener("message", ack);
                ok();
            }
            window.chrome.webview.addEventListener("message", ack);
            post({ index, data });
        });
    }
    if (!hasTransparency || !hasEffect) throw new Error("No nonempty transparent frames");
    effekseer.releaseContext(context);
    post({ result: { peak, renderer } });
}

window.chrome.webview.addEventListener("message", event => {
    render(event.data).catch(error => post({ error: String(error.message || error) }));
}, { once: true });
post({ ready: true });
