-- PC keys observed in ESO's UserSettings.txt. Only the frame limiter has an
-- in-game writer here. The other entries document the file and read back a
-- numeric value when the client exposes one.
local groups = {
    {"Frame pacing", {
        {"GPUSmoothingFrames", "GPU smoothing frames", "An engine frame-smoothing value. Changing it may affect frame pacing and input latency. Compare p95 and p99 frame time because a higher setting can feel less responsive."},
        {"VSYNC_INTERVAL", "VSync interval", "The refresh interval used with VSync. A longer interval may lower the frame-rate ceiling and increase the time between frames."},
    }},
    {"Threads and streaming", {
        {"MaxCoresToUse.4", "CPU core limit", "Limits the cores ESO can request. Restricting it can lower peak CPU usage on some systems and also reduce throughput. Keep the engine default unless troubleshooting."},
        {"RequestedNumJobThreads", "Job threads", "Requests a worker count for the job system. Changes can affect CPU contention and loading. The usual -1 value lets ESO select the count."},
        {"RequestedNumWorkerThreads", "Worker threads", "Requests a worker count for engine tasks. Changes can affect CPU use and streaming. The usual -1 value lets ESO select the count."},
        {"CharacterSelectForceAllCharacterPreloads", "Character select preloading", "A client flag related to preloading character models. More preloading can move work to the character selection screen and may increase memory use."},
        {"PlayerStandInsEnabled.2", "Player stand-ins", "Controls the use of temporary stand-ins for player models. It can affect when models appear during asset loading."},
        {"PlayerStandInsMaxPerFrame", "Player stand-ins per frame", "Limits how much stand-in work ESO processes in one frame. Changes may trade model pop-in for frame-time spikes in crowds."},
        {"MaxNumPetRigs", "Pet rig limit", "An engine limit associated with pet models. It may affect model and animation workload in crowded scenes."},
    }},
    {"Rendering and effects", {
        {"DistantFoliageEnabled", "Distant foliage", "Controls distant plant rendering. Less foliage may reduce GPU work and draw calls in outdoor areas."},
        {"MAX_ANISOTROPY", "Anisotropic filtering", "Changes texture filtering at shallow angles. Greater filtering can cost GPU bandwidth and improve ground texture clarity."},
        {"RAIN_WETNESS", "Rain wetness", "Controls wet-surface effects. The possible GPU savings are scene and weather dependent."},
        {"LENS_FLARE", "Lens flare", "Controls a camera lighting effect. Any GPU savings are likely to be small and scene dependent."},
        {"COLOR_GRADING", "Colour grading", "A post-processing flag associated with colour grading. Changes can affect the appearance of the scene. Benchmark any GPU difference."},
        {"CHARACTER_LIGHTING", "Character lighting", "Controls a character shading option. Changes may alter both character appearance and GPU shading work."},
        {"SOFT_ALPHA", "Soft alpha", "Controls soft blending for some effects. It can affect the edges of translucent effects and GPU blending work."},
        {"WATER_FOAM", "Water foam", "Controls the foam effect on water. Test near water to assess GPU impact."},
        {"FootInverseKineticsEnabled.2", "Foot inverse kinematics", "Controls terrain-aware foot placement. Disabling it may reduce animation work and make characters' feet align less accurately with the terrain."},
        {"DIFFUSE_2_MAPS", "Secondary diffuse maps", "A material-texture flag. If the renderer honours it, it can affect texture sampling and the appearance of materials."},
        {"DETAIL_MAPS", "Detail maps", "Controls fine surface detail textures where supported. Changes may affect GPU texture work."},
        {"NORMAL_MAPS", "Normal maps", "A material-lighting flag. If honoured, it affects surface detail and texture sampling."},
        {"SPECULAR_MAPS", "Specular maps", "A material-highlight flag. If honoured, it affects highlights and texture sampling."},
        {"SIMPLE_SHADERS", "Simple shaders", "An engine shader flag. Its availability and performance impact depend on the renderer and client build."},
        {"HIGH_RESOLUTION_SHADOWS", "High-resolution shadow flag", "An engine shadow flag. The Video shadow setting can override it. More detailed shadow maps can require additional GPU time and memory."},
        {"PARTICLE_DENSITY", "Particle density flag", "An engine particle-quality value. Its effect can overlap the exposed particle controls. Compare the same effects-heavy scene."},
        {"ParticlesEnabled", "Particle renderer flag", "An engine particle flag that can affect scene readability. Use the exposed particle distance and count controls to tune effects while retaining their visibility."},
    }},
    {"Audio and profiling", {
        {"SPATIAL_SOUND_QUALITY", "Spatial audio quality", "Controls the quality of spatial audio when it is enabled. Higher quality can add audio processing work. Compare the same effects-heavy encounter to assess the cost."},
        {"SPATIAL_SOUND", "Spatial audio", "Controls positional audio when supported. Its CPU cost depends on the output device and the sounds being played."},
        {"StartLuaProfilingOnUILoad", "Profile Lua on load", "Starts UI script profiling during load when supported. Profiling adds measurement overhead and can change the results you are trying to measure."},
        {"ProfileControlCreation", "Profile UI control creation", "An engine diagnostic flag for UI control creation. Treat the results of a profiled session separately because profiling may add overhead."},
        {"EnableLuaClassVerification", "Verify Lua classes", "An engine diagnostic flag for Lua objects. Its effect on load time and script work is client dependent."},
    }},
}

local settings = {}
for _, group in ipairs(groups) do
    for _, entry in ipairs(group[2]) do
        settings[#settings + 1] = {
            key = "cvar:" .. entry[1], cvar = entry[1], name = entry[2], category = group[1], fileOnly = true,
            info = {
                description = "UserSettings.txt entry · SET " .. entry[1],
                performance = entry[3],
                values = "Close ESO before editing the matching key. Keep a copy of your original value and relaunch ESO before benchmarking. If the key is absent, leave it at the client default.",
            },
        }
    end
end

GeurtsESOBeast.performance.hiddenSettings = settings
