//! The power-flyout options tweak (replaces ShutdownAndDontUpdate.exe).
//! Windows reads this value from the 64-bit view only, hence [`View::Registry64`].

use super::registry::{self, Hive, RegData, View};
use super::{TweakResult, describe_io};

const PATH: &str = r"SOFTWARE\Microsoft\WindowsUpdate\Orchestrator";
const VALUE_NAME: &str = "ShutdownFlyoutOptions";

/// Which entries Windows offers in the Start menu power flyout.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[allow(clippy::enum_variant_names)] // names mirror the C# ShutdownFlyoutMode
pub enum Mode {
    /// Plain "Shut down"/"Restart" are back next to the update variants (0xF).
    UpdatesOptional,
    /// Windows default: only "Update and shut down"/"Update and restart" (0xA).
    UpdatesForced,
    /// No update entries at all, just "Shut down"/"Restart" (0x0).
    UpdatesHidden,
}

impl Mode {
    fn value(self) -> u32 {
        match self {
            Mode::UpdatesOptional => 0xF,
            Mode::UpdatesForced => 0xA,
            Mode::UpdatesHidden => 0x0,
        }
    }
}

pub fn set(mode: Mode) -> TweakResult {
    registry::set_value(Hive::LocalMachine, View::Registry64, PATH, VALUE_NAME, RegData::Dword(mode.value()))
        .map_err(|e| describe_io(&e))
}

/// The mode currently configured, or `None` when Windows has not been told either way (or it can't be read).
pub fn current() -> Option<Mode> {
    match registry::get_dword(Hive::LocalMachine, View::Registry64, PATH, VALUE_NAME) {
        Ok(Some(0xF)) => Some(Mode::UpdatesOptional),
        Ok(Some(0xA)) => Some(Mode::UpdatesForced),
        Ok(Some(0x0)) => Some(Mode::UpdatesHidden),
        _ => None,
    }
}
