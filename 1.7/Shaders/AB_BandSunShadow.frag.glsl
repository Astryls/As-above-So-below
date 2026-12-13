#version 450

layout(location = 0) in float projectedZ;
layout(location = 1) flat in vec2 bandBounds;
layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform MaterialUniforms
{
    vec4 _Color; // @color @default = vec4(1.0, 1.0, 1.0, 1.0) - sun shadow colour
} uMaterial;

void main()
{
    if (projectedZ < bandBounds.x || projectedZ >= bandBounds.y)
        discard;
    outColor = uMaterial._Color;
}
