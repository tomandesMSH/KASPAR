//! The plain tweaks - ported 1:1 from the former PyInstaller scripts in scripts/apply and scripts/revert.
//! KASPAR relaunches itself elevated at startup, so no per-tweak UAC handling is needed here.

use std::time::Duration;

use super::process::{self, RunError};
use super::registry::{self, Hive, RegData, RegValue, RegistryTweak, View};
use super::{TweakResult, describe_io};

const HKCU: Hive = Hive::CurrentUser;
const HKLM: Hive = Hive::LocalMachine;

const CONTENT_DELIVERY_MANAGER: &str = r"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
const CLASSIC_MENU_CLSID: &str = r"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";

pub static ADVERTISEMENT_ID: RegistryTweak = RegistryTweak(&[
    RegValue::dword(HKCU, r"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, Some(1)),
    RegValue::dword(
        HKCU,
        r"Software\Microsoft\Windows\CurrentVersion\Privacy",
        "TailoredExperiencesWithDiagnosticDataEnabled",
        0,
        Some(1),
    ),
    RegValue::dword(HKCU, CONTENT_DELIVERY_MANAGER, "SubscribedContent-338393Enabled", 0, Some(1)),
    RegValue::dword(HKCU, CONTENT_DELIVERY_MANAGER, "SubscribedContent-353694Enabled", 0, Some(1)),
    RegValue::dword(HKLM, r"Software\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0, Some(3)),
]);

pub static START_ADS: RegistryTweak =
    RegistryTweak(&[RegValue::dword(HKCU, CONTENT_DELIVERY_MANAGER, "SystemPaneSuggestionsEnabled", 0, Some(1))]);

pub static DYNAMIC_SEARCH: RegistryTweak = RegistryTweak(&[RegValue::dword(
    HKCU,
    r"Software\Microsoft\Windows\CurrentVersion\SearchSettings",
    "IsDynamicSearchBoxEnabled",
    0,
    Some(1),
)]);

pub static DETAILED_SHUTDOWN: RegistryTweak = RegistryTweak(&[RegValue::dword(
    HKLM,
    r"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System",
    "VerboseStatus",
    1,
    None,
)]);

pub static END_TASK: RegistryTweak = RegistryTweak(&[RegValue::dword(
    HKCU,
    r"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarDeveloperSettings",
    "TaskbarEndTask",
    1,
    None,
)]);

pub static DROP_FILE_REMOVE: RegistryTweak = RegistryTweak(&[
    RegValue::dword(
        HKLM,
        r"SYSTEM\ControlSet001\Control\FeatureManagement\Overrides\14\3895955085",
        "EnabledState",
        1,
        None,
    ),
    RegValue::dword(
        HKLM,
        r"SYSTEM\ControlSet001\Control\FeatureManagement\Overrides\14\3895955085",
        "EnabledStateOptions",
        0,
        None,
    ),
]);

pub static LOCAL_SEARCH: RegistryTweak = RegistryTweak(&[
    RegValue::dword(HKCU, r"Software\Policies\Microsoft\Explorer", "DisableSearchBoxSuggestions", 1, None),
    RegValue::dword(HKLM, r"SOFTWARE\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, None),
]);

pub static ASK_COPILOT: RegistryTweak = RegistryTweak(&[
    RegValue::string(
        HKCU,
        r"Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked",
        "{CB3B0003-8088-4EDE-8769-8B354AB2FF8C}",
        "",
        None,
    ),
    RegValue::string(
        HKCU,
        r"Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked",
        "{241F3F77-3B9E-4C64-8E2E-1A7C62C2F1AE}",
        "",
        None,
    ),
]);

/// 510 is Windows' default Flags bitmask (SKF_AVAILABLE|HOTKEYACTIVE|CONFIRMHOTKEY|...); 506 clears
/// just SKF_HOTKEYACTIVE (0x4), so Sticky Keys stays toggleable in Settings but the Shift x5 popup is gone.
pub static STICKY_KEYS_HOTKEY: RegistryTweak =
    RegistryTweak(&[RegValue::string(HKCU, r"Control Panel\Accessibility\StickyKeys", "Flags", "506", Some("510"))]);

/// Empty InprocServer32 default value under this CLSID makes Explorer use the classic context menu.
pub fn classic_rclick_apply() -> TweakResult {
    let path = format!(r"{CLASSIC_MENU_CLSID}\InprocServer32");
    registry::set_value(HKCU, View::Default, &path, "", RegData::Str("")).map_err(|e| describe_io(&e))?;
    restart_explorer()
}

pub fn classic_rclick_revert() -> TweakResult {
    let path = format!(r"{CLASSIC_MENU_CLSID}\InprocServer32");
    registry::delete_key(HKCU, &path).map_err(|e| describe_io(&e))?;
    registry::delete_key(HKCU, CLASSIC_MENU_CLSID).map_err(|e| describe_io(&e))?;
    restart_explorer()
}

fn restart_explorer() -> TweakResult {
    let mut kill = process::hidden("taskkill.exe");
    kill.args(["/im", "explorer.exe", "/f"]);
    match process::run_with_timeout(kill, Duration::from_secs(15)) {
        Ok(_) => {}
        Err(RunError::TimedOut) => return Err("Timed out while restarting Explorer.".to_owned()),
        Err(RunError::Start(e)) => return Err(format!("Could not restart Explorer: {e}")),
    }

    std::process::Command::new("explorer.exe").spawn().map(drop).map_err(|e| format!("Could not start Explorer: {e}"))
}
