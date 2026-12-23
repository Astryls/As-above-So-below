#version 450

// Writes depth only: the def turns colour writes off (SectionLayer_ABOverhang).

layout(location = 0) out vec4 outColor;

void main()
{
    outColor = vec4(0.0);
}
