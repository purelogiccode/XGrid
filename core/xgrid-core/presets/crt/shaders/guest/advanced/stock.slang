#version 450

/*
 * XGrid's own passthrough pass, written from scratch for the bundled CRT
 * Guest Advanced preset. The preset uses it as its input and stock pass; the
 * upstream file had no license header, so this replacement keeps the shader
 * bundle's licensing record complete.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 * Copyright (C) 2026 XGrid contributors
 */

layout(push_constant) uniform Push
{
    vec4 SourceSize;
    vec4 OriginalSize;
    vec4 OutputSize;
    uint FrameCount;
} params;

layout(std140, set = 0, binding = 0) uniform UBO
{
    mat4 MVP;
} global;

#pragma stage vertex
layout(location = 0) in vec4 Position;
layout(location = 1) in vec2 TexCoord;
layout(location = 0) out vec2 vTexCoord;

void main()
{
    gl_Position = global.MVP * Position;
    vTexCoord = TexCoord;
}

#pragma stage fragment
layout(location = 0) in vec2 vTexCoord;
layout(location = 0) out vec4 FragColor;
layout(set = 0, binding = 2) uniform sampler2D Source;

void main()
{
    FragColor = vec4(texture(Source, vTexCoord).rgb, 1.0);
}
