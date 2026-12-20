//! Decide when to open the app and whether a specific replay build is required.
//! The Windows host continues to own processes, registry, mutexes and paths.

#[no_mangle]
extern "C" fn water_windows_watch_v1(game_running: u32, seen_game: u32, stopped_polls: u32) -> i32 {
    if game_running > 1 || seen_game > 1 {
        return -1;
    }
    // Bits 0-1: missed polls, bit 2: keep seen flag, bit 3: try opening.
    if game_running == 1 {
        return if seen_game == 1 { 4 } else { 8 };
    }
    let stopped = stopped_polls.saturating_add(1).min(2);
    (stopped | if stopped < 2 { seen_game << 2 } else { 0 }) as i32
}

#[no_mangle]
extern "C" fn water_replay_launcher_v1(
    build_folder: u32,
    other_builds: u32,
    build_exe: u32,
) -> i32 {
    if build_folder > 1 || other_builds > 1 || build_exe > 1 {
        return -1;
    }
    if build_folder == 0 && other_builds == 1 {
        2 // Missing recorded build.
    } else if build_exe == 1 {
        1 // Specific client executable exists.
    } else {
        0 // Use the normal game launcher.
    }
}
