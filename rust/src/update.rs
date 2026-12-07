//! Self-update through Velopack, from the GitHub releases of the repository. All calls block; run them off the UI thread.

use velopack::sources::GithubSource;
use velopack::{UpdateCheck, UpdateInfo, UpdateManager};

const REPO_URL: &str = "https://github.com/tomandesMSH/KASPAR";

fn manager() -> Option<UpdateManager> {
    // Fails when KASPAR is not installed through Velopack (e.g. `cargo run`): no updates then.
    UpdateManager::new(GithubSource::new(REPO_URL, None, false), None, None).ok()
}

/// The available update, or `None` if there is none or the check failed (no network, no releases, not installed).
pub fn check() -> Option<UpdateInfo> {
    match manager()?.check_for_updates() {
        Ok(UpdateCheck::UpdateAvailable(info)) => Some(*info),
        _ => None,
    }
}

/// Downloads the update, calling `on_progress` with 0-100 as it goes.
pub fn download(update: &UpdateInfo, on_progress: impl Fn(i16) + Send + 'static) -> Result<(), String> {
    let manager = manager().ok_or("KASPAR is not installed, so it cannot update itself.")?;
    let (tx, rx) = std::sync::mpsc::channel::<i16>();
    let forward = std::thread::spawn(move || {
        for percent in rx {
            on_progress(percent);
        }
    });
    let result = manager.download_updates(update, Some(tx)).map_err(|e| e.to_string());
    let _ = forward.join();
    result
}

/// Exits KASPAR, applies the update and starts the new version. Only returns on failure.
pub fn apply_and_restart(update: &UpdateInfo) -> Result<(), String> {
    let manager = manager().ok_or("KASPAR is not installed, so it cannot update itself.")?;
    manager.apply_updates_and_restart(&update.TargetFullRelease).map_err(|e| e.to_string())
}
