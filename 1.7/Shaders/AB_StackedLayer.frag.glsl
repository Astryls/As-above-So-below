#version 450

// One lower floor's image, drawn onto the scene image. The image holds its floor alone on a
// clear of (0,0,0,0): RGB premultiplied by coverage, alpha the coverage. The pipeline blends
// One, OneMinusSrcAlpha. Only the part of the image drawn this frame is used.
// Drain and haze work on the premultiplied colour, so a half covered pixel takes half the haze
// and the floors behind it keep the rest of their share.

layout(location = 1) in vec2 vUv;

layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _Rect;      // @default = vec4(0.0, 0.0, 1.0, 1.0) - drawn part: u0, v0, u1, v1 from the bottom left
    vec4 _HazeColor; // @default = vec4(0.72, 0.78, 0.86, 1.0) - haze colour, straight (not premultiplied)
    float _Tint;     // @default = 1.0 - the depth dim
    float _Haze;     // @default = 0.0 - haze amount, 0..1
    float _Drain;    // @default = 0.0 - colour drained, 0..1
} u;

layout(set = 2, binding = 1) uniform sampler2D _MainTex; // @default = black

void main()
{
    if (vUv.x < u._Rect.x || vUv.x > u._Rect.z || vUv.y < u._Rect.y || vUv.y > u._Rect.w)
        discard;
    vec4 l = texture(_MainTex, vec2(vUv.x, 1.0 - vUv.y));
    float a = clamp(l.a, 0.0, 1.0);
    vec3 rgb = l.rgb * u._Tint;
    float grey = dot(rgb, vec3(0.299, 0.587, 0.114));
    rgb = mix(rgb, vec3(grey), u._Drain);
    rgb = mix(rgb, u._HazeColor.rgb * a, u._Haze);
    outColor = vec4(rgb, a);
}
