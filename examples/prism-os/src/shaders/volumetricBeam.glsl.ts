export const volumetricBeamVertexShader = /* glsl */ `
  varying vec2 vUv;
  varying vec3 vNormalView;
  varying vec3 vViewDir;

  void main() {
    vUv = uv;
    vec4 mvPosition = modelViewMatrix * vec4(position, 1.0);
    vNormalView = normalize(normalMatrix * normal);
    vViewDir = normalize(-mvPosition.xyz);
    gl_Position = projectionMatrix * mvPosition;
  }
`;

export const volumetricBeamFragmentShader = /* glsl */ `
  uniform float uTime;
  uniform vec3 uColor;
  uniform vec3 uSecondaryColor;
  uniform float uDensity;
  uniform float uAudioEnergy;
  uniform float uPulse;

  varying vec2 vUv;
  varying vec3 vNormalView;
  varying vec3 vViewDir;

  float hash(vec2 p) {
    return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453123);
  }

  float noise(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(
      mix(hash(i + vec2(0.0, 0.0)), hash(i + vec2(1.0, 0.0)), u.x),
      mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), u.x),
      u.y
    );
  }

  void main() {
    float ndotv = abs(dot(normalize(vNormalView), normalize(vViewDir)));
    float edgeFade = pow(ndotv, 2.2);

    float topFade = smoothstep(1.0, 0.72, vUv.y);
    float bottomFade = smoothstep(0.0, 0.45, vUv.y);
    float verticalFade = topFade * bottomFade;

    float streaks = noise(vec2(vUv.x * 14.0, vUv.y * 3.5 + uTime * 0.28));
    float fineDust = noise(vec2(vUv.x * 28.0 - uTime * 0.12, vUv.y * 8.0 + uTime * 0.45));
    float modulation = 0.52 + 0.3 * streaks + 0.18 * fineDust;

    vec3 beamCol = mix(uSecondaryColor, uColor, smoothstep(0.15, 0.85, vUv.y));
    float energyBoost = 1.0 + clamp(uAudioEnergy, 0.0, 1.0) * 0.35 + clamp(uPulse, 0.0, 1.0) * 0.4;
    float alpha = edgeFade * verticalFade * modulation * 0.14 * clamp(uDensity, 0.0, 1.5) * energyBoost;

    gl_FragColor = vec4(beamCol * 0.92, clamp(alpha, 0.0, 0.36));
  }
`;
