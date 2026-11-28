export const causticFieldVertexShader = /* glsl */ `
  varying vec2 vUv;
  varying vec3 vWorldPos;

  void main() {
    vUv = uv;
    vec4 worldPos = modelMatrix * vec4(position, 1.0);
    vWorldPos = worldPos.xyz;
    gl_Position = projectionMatrix * viewMatrix * worldPos;
  }
`;

export const causticFieldFragmentShader = /* glsl */ `
  uniform float uTime;
  uniform vec3 uPrimaryColor;
  uniform vec3 uSecondaryColor;
  uniform vec3 uRimColor;
  uniform float uDispersion;
  uniform float uIntensity;
  uniform float uPulseProgress;
  uniform float uPulseStrength;
  uniform float uAudioBass;

  varying vec2 vUv;
  varying vec3 vWorldPos;

  // Strictly bounded [0.0, 1.0] optical caustic interference pattern (never blows out HDR)
  float causticPattern(vec2 p, float t) {
    vec2 q = p;
    float accum = 0.0;
    for (int i = 0; i < 3; i++) {
      float fi = float(i + 1);
      float angle = t * (0.28 + 0.09 * fi) + fi * 1.3;
      mat2 rot = mat2(cos(angle), -sin(angle), sin(angle), cos(angle));
      q = rot * q * 1.18 + vec2(sin(t * 0.35 + fi), cos(t * 0.29 - fi)) * 0.6;
      float wave = abs(sin(q.x * 2.1 + cos(q.y * 1.9 + t * 0.6)));
      float filament = pow(clamp(1.0 - wave, 0.0, 1.0), 5.0);
      accum += filament * (0.55 / fi);
    }
    return clamp(accum, 0.0, 1.0);
  }

  void main() {
    vec2 centered = (vUv - 0.5) * 2.0;
    float r = length(centered);
    if (r > 1.0) discard;

    float radialMask = smoothstep(1.0, 0.22, r) * smoothstep(0.05, 0.2, r);
    float angle = atan(centered.y, centered.x);

    // Chromatic RGB caustic dispersion offset
    vec2 baseCoord = centered * 2.4;
    float disp = 0.055 * clamp(uDispersion, 0.0, 1.0);
    float t = uTime * 0.55;

    float cR = causticPattern(baseCoord + vec2(disp, -disp * 0.6), t);
    float cG = causticPattern(baseCoord, t + 0.12);
    float cB = causticPattern(baseCoord - vec2(disp, disp * 0.6), t + 0.24);

    vec3 causticCol =
      uRimColor * cR * 0.55 +
      uPrimaryColor * cG * 0.85 +
      uSecondaryColor * cB * 0.65;

    // Precision concentric optical reticle rings
    float ring1 = smoothstep(0.011, 0.0, abs(r - 0.34));
    float ring2 = smoothstep(0.009, 0.0, abs(r - 0.62));
    float ring3 = smoothstep(0.008, 0.0, abs(r - 0.88));
    float ticks = step(0.92, cos(angle * 48.0)) * smoothstep(0.028, 0.0, abs(r - 0.62));
    vec3 reticle = mix(uPrimaryColor, uRimColor, 0.35) * (ring1 * 0.42 + ring2 * 0.32 + ring3 * 0.24 + ticks * 0.45);

    // Expanding optical shockwave pulse on interaction
    float waveRadius = uPulseProgress * 1.05;
    float wave = exp(-pow((r - waveRadius) * 16.0, 2.0)) * (1.0 - uPulseProgress) * uPulseStrength;
    vec3 shockwave = mix(uPrimaryColor, uRimColor, 0.4) * wave * 1.35;

    float audioLift = 1.0 + clamp(uAudioBass, 0.0, 1.0) * 0.4;
    vec3 finalColor = clamp(
      (causticCol * radialMask * 0.68 * audioLift + reticle * 0.52 + shockwave) * clamp(uIntensity, 0.2, 1.25),
      0.0,
      1.6
    );
    float alpha = clamp(
      (length(causticCol) * radialMask * 0.42 + (ring1 + ring2 + ring3) * 0.28 + wave * 0.72) * clamp(uIntensity, 0.2, 1.2),
      0.0,
      0.85
    );

    gl_FragColor = vec4(finalColor, alpha);
  }
`;
