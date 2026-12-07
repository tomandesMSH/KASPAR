//! The tweaks themselves - ported 1:1 from `src/KASPAR/Services/Tweaks`.
//!
//! Everything here is blocking; the UI runs it on a worker thread (see `runner.rs`).
//! On non-Windows hosts the Windows-only parts compile to stubs that return an error,
//! so the UI can still be built and previewed there.

pub mod countries;
pub mod library;
pub mod local_account;
pub mod mic;
pub mod power_plan;
pub mod process;
pub mod region;
pub mod registry;
pub mod restore_point;
pub mod shutdown_flyout;

/// Every tweak reports failure as a user-facing message.
pub type TweakResult<T = ()> = Result<T, String>;

pub const ACCESS_DENIED: &str = "Access denied - run KASPAR as administrator.";

#[cfg(not(windows))]
pub const UNSUPPORTED: &str = "This tweak is only available on Windows.";

/// Turns an I/O error into the message shown to the user; "access denied" gets the admin hint.
pub fn describe_io(e: &std::io::Error) -> String {
    if is_access_denied(e) { ACCESS_DENIED.to_owned() } else { e.to_string() }
}

pub fn is_access_denied(e: &std::io::Error) -> bool {
    e.kind() == std::io::ErrorKind::PermissionDenied || e.raw_os_error() == Some(5)
}
