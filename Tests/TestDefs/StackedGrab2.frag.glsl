#version 450
// Test only: the scene grab "StackedGrab2" at half brightness, opaque.
layout(location = 0) out vec4 outColor;
layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _Color; // @color @default = vec4(1.0, 1.0, 1.0, 1.0)
    float _ShiftLeft; // @default = 0.0
} u;
layout(set = 2, binding = 1) uniform sampler2D _GrabStackedGrab2;
void main()
{
    vec2 size = vec2(textureSize(_GrabStackedGrab2, 0));
    vec2 uv = (gl_FragCoord.xy - vec2(u._ShiftLeft * size.y, 0.0)) / size;
    outColor = vec4(texture(_GrabStackedGrab2, uv).rgb * 0.5, 1.0);
}
