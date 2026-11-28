export const photonicDustVertexShader = /* glsl */ `
  attribute float aScale;
  attribute float aPhase;
  attribute vec3 aColorMix;

  uniform float uTime;
  uniform float uPixelRatio;
  uniform float uAudioBass;
  uniform float uAudioTreble;
  uniform float uPulse;

  varying vec3 vColorMix;
  varying float vTwinkle;

  void main() {
    vec3 pos = position;
    float orbitAngle = uTime * (0.045 + aScale * 0.015) + aPhase;

    // Gentle spiral drift + vertical harmonic oscillation
    float cosA = cos(orbitAngle * 0.25);
    float sinA = sin(orbitAngle * 0.25);
    vec2 rotated = mat2(cosA, -sinA, sinA, cosA) * pos.xz;
    pos.x = rotated.x;
    pos.z = rotated.y;
    pos.y += sin(uTime * 0.6 + aPhase * 3.0) * 0.38;

    // Audio & interaction radial breathing
    float expand = 1.0 + uAudioBass * 0.08 + uPulse * 0.06;
    pos.xz *= expand;

    vec4 mvPosition = modelViewMatrix * vec4(pos, 1.0);
    gl_Position = projectionMatrix * mvPosition;

    float twinkle = 0.55 + 0.45 * sin(uTime * (1.8 + aScale) + aPhase * 6.2831);
    vTwinkle = twinkle + uAudioTreble * 0.45 + uPulse * 0.5;
    vColorMix = aColorMix;

    float pointSize = aScale * (26.0 + uAudioTreble * 14.0) * uPixelRatio / max(1.5, -mvPosition.z);
    gl_PointSize = clamp(pointSize, 1.5, 42.0);
  }
`;

export const photonicDustFragmentShader = /* glsl */ `
  uniform vec3 uPrimaryColor;
  uniform vec3 uSecondaryColor;
  uniform vec3 uRimColor;

  varying vec3 vColorMix;
  varying float vTwinkle;

  void main() {
    vec2 uv = gl_PointCoord - 0.5;
    float d = length(uv);
    if (d > 0.5) discard;

    // Soft bokeh core with luminous halo
    float core = exp(-d * d * 26.0);
    float halo = smoothstep(0.5, 0.08, d) * 0.45;
    float intensity = (core + halo) * vTwinkle;

    vec3 col =
      uPrimaryColor * vColorMix.x +
      uSecondaryColor * vColorMix.y +
      uRimColor * vColorMix.z;

    gl_FragColor = vec4(col * 1.45, clamp(intensity, 0.0, 0.95));
  }
`;
