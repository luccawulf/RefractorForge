using System.Numerics;

/// <summary>Everything the Lighting window can change short of lamps and bakes, as it stood when the level was opened or
/// last saved - what "Reset lighting" goes back to. <c>Daylight</c> is the traced light's settings as JSON.</summary>
sealed record LightingState(string Daylight, bool SunOverride, float SunAz, float SunEl, bool SunEdited, bool WriteSun,
    Vector3 GlobalAmb, Vector3 Amb, Vector3 Diffuse, Vector3 Specular, bool LightingDirty, bool ByHand,
    bool FogEnabled, Vector3 FogColor, float FogStart, float FogEnd, float ViewDistance, Vector3 CloudColor, float NightAmount,
    bool EnvWriteFog, bool EnvWriteView, bool GameLighting);
