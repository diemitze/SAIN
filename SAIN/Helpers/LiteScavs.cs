namespace SAIN.Helpers;

/// <summary>
/// Plain statics mirrored from the BepInEx config so hot paths don't walk ConfigEntry chains.
/// </summary>
public static class LiteScavs
{
    public static bool Enabled = true;

    // Not scav specific, lives here so the vision hot path reads a plain static.
    public static bool CorrectVisionTiming = true;

    // Unknown, unseen AI enemies of a scav only need bookkeeping a few times a second.
    public const float IDLE_AI_ENEMY_TICK = 0.25f;

    public const float COVER_SCAN_INTERVAL = 0.3f;
    public const float COVER_QUERY_INTERVAL = 8f;
    public const int COVER_COLLIDERS_PER_FRAME = 1;

    // NavMesh samples per heard sound (others get 20, each with a path calc).
    public const int HEARING_DISPERSION_TRIES = 5;

    // Every Nth pass of the enemy place job.
    public const int PLACE_JOB_STRIDE = 3;
}
