const post = (message) => window.chrome.webview.postMessage(message);

function shader(gl, type, source) {
    const compiled = gl.createShader(type);
    gl.shaderSource(compiled, source);
    gl.compileShader(compiled);
    if (!gl.getShaderParameter(compiled, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(compiled));
    return compiled;
}

async function setTexture(gl, target, slot, pathname) {
    const response = await fetch(pathname);
    if (!response.ok) throw new Error("Missing frame " + pathname);
    const bitmap = await createImageBitmap(await response.blob(), { imageOrientation: "flipY" });
    try {
        gl.activeTexture(gl.TEXTURE0 + slot);
        gl.bindTexture(gl.TEXTURE_2D, target);
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, bitmap);
    } finally { bitmap.close(); }
}

async function render({ width, height, frames, before }) {
    const canvas = document.querySelector("canvas");
    canvas.width = width;
    canvas.height = height;
    const gl = canvas.getContext("webgl2", { alpha: false, preserveDrawingBuffer: true });
    if (!gl) throw new Error("WebGL2 unavailable");
    canvas.addEventListener("webglcontextlost", () => post({ error: "WebGL2 context lost" }), { once: true });
    const response = await fetch("/transition.glsl");
    if (!response.ok) throw new Error("Missing shader");
    const body = await response.text();
    const program = gl.createProgram();
    gl.attachShader(program, shader(gl, gl.VERTEX_SHADER, `#version 300 es
        out vec2 uv;
        void main() {
            vec2 p = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
            uv = p;
            gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0);
        }`));
    gl.attachShader(program, shader(gl, gl.FRAGMENT_SHADER, `#version 300 es
        precision highp float;
        uniform sampler2D fromFrame;
        uniform sampler2D toFrame;
        uniform float ratio;
        uniform float progress;
        in vec2 uv;
        out vec4 pixel;
        vec4 getFromColor(vec2 p) { return texture(fromFrame, p); }
        vec4 getToColor(vec2 p) { return texture(toFrame, p); }
        ${body}
        void main() {
            if (progress <= 0.0) pixel = getFromColor(uv);
            else if (progress >= 1.0) pixel = getToColor(uv);
            else pixel = transition(uv);
        }`));
    gl.linkProgram(program);
    if (!gl.getProgramParameter(program, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(program));
    gl.useProgram(program);
    const uniform = (name) => gl.getUniformLocation(program, name);
    gl.uniform1i(uniform("fromFrame"), 0);
    gl.uniform1i(uniform("toFrame"), 1);
    gl.uniform1f(uniform("ratio"), width / height);
    gl.uniform3f(uniform("color"), 1, 1, 1);
    gl.uniform1f(uniform("amplitude"), 30);
    gl.uniform1f(uniform("speed"), 30);
    gl.uniform2f(uniform("center"), .5, .5);
    gl.uniform1f(uniform("refraction"), .015);
    gl.uniform1f(uniform("highlight"), .5);
    const textures = [0, 1].map((slot) => {
        const texture = gl.createTexture();
        gl.activeTexture(gl.TEXTURE0 + slot);
        gl.bindTexture(gl.TEXTURE_2D, texture);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
        return texture;
    });
    gl.viewport(0, 0, width, height);
    const phase = uniform("progress");
    const end = frames - 1;
    for (let index = 0; index < frames; index++) {
        if (index < before) await setTexture(gl, textures[0], 0, "/from/" + index + ".png");
        if (index === 0 || index > before) await setTexture(gl, textures[1], 1, "/to/" + Math.max(0, index - before) + ".png");
        gl.uniform1f(phase, index / end);
        gl.drawArrays(gl.TRIANGLES, 0, 3);
        const data = canvas.toDataURL("image/png").split(",")[1];
        await new Promise(ok => {
            function ack(event) {
                if (event.data !== index) return;
                window.chrome.webview.removeEventListener("message", ack);
                ok();
            }
            window.chrome.webview.addEventListener("message", ack);
            post({ index, data });
        });
    }
    const ext = gl.getExtension("WEBGL_debug_renderer_info");
    post({ result: { renderer: gl.getParameter(ext ? ext.UNMASKED_RENDERER_WEBGL : gl.RENDERER) } });
}

window.chrome.webview.addEventListener("message", event => {
    render(event.data).catch(error => post({ error: String(error.message || error) }));
}, { once: true });
post({ ready: true });
