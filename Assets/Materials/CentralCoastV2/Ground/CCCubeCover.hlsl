#ifndef CC_CUBE_COVER_INCLUDED
#define CC_CUBE_COVER_INCLUDED

// Filled by CubeController_CCV3.PublishDetailCover (16 = MaxCoverCubes).
float4 _CCCoverRects[16];    // xMin, zMin, xMax, zMax of each cube's terrain
float4 _CCCoverValues[16];   // x = grass cover, y = burn amount
float  _CCCoverCount;

// Cover values of the cube that contains this world position. Outside every cube (or before Play): full grass.
void CCCubeCover_float(float3 WorldPos, out float GrassCover, out float BurnAmount)
{
    GrassCover = 1;
    BurnAmount = 0;
    for (int i = 0; i < 16; i++)
    {
        if (i >= (int)_CCCoverCount) break;
        float4 r = _CCCoverRects[i];
        if (WorldPos.x >= r.x && WorldPos.x <= r.z && WorldPos.z >= r.y && WorldPos.z <= r.w)
        {
            GrassCover = _CCCoverValues[i].x;
            BurnAmount = _CCCoverValues[i].y;
            break;
        }
    }
}

#endif
