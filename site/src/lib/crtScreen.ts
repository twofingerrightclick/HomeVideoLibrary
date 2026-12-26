export interface CrtScreen {
  /** Draws the current video frame. `power` runs from 0 (off) through a bright beam to 1 (full picture). */
  draw(video: HTMLVideoElement, power: number): void;
}

const VERTEX = `#version 300 es
out vec2 point;
void main() {
  // One triangle that covers the canvas; point is -1..1 across it.
  point = vec2(gl_VertexID == 1 ? 3.0 : -1.0, gl_VertexID == 2 ? 3.0 : -1.0);
  gl_Position = vec4(point, 0.0, 1.0);
}`;

const FRAGMENT = `#version 300 es
precision highp float;
uniform sampler2D picture;
uniform float power;
uniform float lineHeight;
in vec2 point;
out vec4 color;

void main() {
  // Bulge: the further along one axis, the more the other bends outwards.
  vec2 p = point * (1.0 + vec2(0.018, 0.025) * point.yx * point.yx);
  float edge = 1.0 - smoothstep(0.985, 1.0, max(abs(p.x), abs(p.y)));

  // Switching on: a beam spreads sideways, then opens into the picture.
  float open = 1.0 - pow(1.0 - clamp((power - 0.28) / 0.72, 0.0, 1.0), 3.0);
  vec2 beam = vec2(smoothstep(0.0, 0.28, power), mix(0.008, 1.0, open));
  float lit = step(abs(p.x), beam.x) * step(abs(p.y), beam.y);
  vec2 uv = vec2(p.x, p.y / beam.y) * 0.5 + 0.5;

  vec3 rgb = texture(picture, uv, -0.6).rgb;
  rgb = mix(vec3(0.93, 0.93, 0.91), rgb, smoothstep(0.28, 0.7, power)) * (1.0 + 0.5 * (1.0 - open));

  rgb *= 0.95 + 0.05 * cos(gl_FragCoord.y * 6.28318 / lineHeight);
  rgb *= 1.0 - 0.28 * pow(dot(point, point) * 0.5, 2.0);
  // A soft reflection from a window up and to the left.
  float glare = smoothstep(0.9, 0.0, length((point - vec2(-0.62, 0.72)) * vec2(1.0, 1.5)));
  color = vec4(rgb * lit * edge + 0.035 * glare * edge, 1.0);
}`;

/** Creates a curved-glass picture tube on the canvas, or returns null when WebGL 2 is unavailable. */
export function createCrtScreen(canvas: HTMLCanvasElement): CrtScreen | null {
  const gl = canvas.getContext('webgl2', { alpha: false, antialias: false });
  const program = gl?.createProgram();
  if (!gl || !program) return null;

  for (const [type, source] of [[gl.VERTEX_SHADER, VERTEX], [gl.FRAGMENT_SHADER, FRAGMENT]] as const) {
    const shader = gl.createShader(type);
    if (!shader) return null;
    gl.shaderSource(shader, source);
    gl.compileShader(shader);
    gl.attachShader(program, shader);
  }
  gl.linkProgram(program);
  if (!gl.getProgramParameter(program, gl.LINK_STATUS)) return null;
  gl.useProgram(program);

  gl.bindTexture(gl.TEXTURE_2D, gl.createTexture());
  gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, true);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
  // Mipmaps keep small interface text from shimmering when the picture is drawn below its own size.
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_LINEAR);

  const power = gl.getUniformLocation(program, 'power');
  const lineHeight = gl.getUniformLocation(program, 'lineHeight');
  let drawnTime = -1;

  return {
    draw(video, powerValue) {
      const scale = Math.min(window.devicePixelRatio || 1, 2);
      const width = Math.round(canvas.clientWidth * scale);
      const height = Math.round(canvas.clientHeight * scale);
      const resized = canvas.width !== width || canvas.height !== height;
      const newFrame = video.currentTime !== drawnTime;
      if (!width || !height || video.readyState < video.HAVE_CURRENT_DATA || (!resized && !newFrame && powerValue >= 1)) return;

      if (resized) {
        canvas.width = width;
        canvas.height = height;
        gl.viewport(0, 0, width, height);
      }
      if (newFrame) {
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, video);
        gl.generateMipmap(gl.TEXTURE_2D);
        drawnTime = video.currentTime;
      }
      gl.uniform1f(power, powerValue);
      gl.uniform1f(lineHeight, 3 * scale);
      gl.drawArrays(gl.TRIANGLES, 0, 3);
    },
  };
}
