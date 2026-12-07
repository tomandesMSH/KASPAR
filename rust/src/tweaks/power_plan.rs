//! Manages Windows power plans via powrprof.dll (replaces PowerPlan.exe, which shelled out to powercfg.exe).

use super::TweakResult;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum BasePlan {
    PowerSaver,
    Balanced,
    HighPerformance,
    UltimatePerformance,
}

/// A plan's GUID is kept as a `u128` so this type is the same on every platform.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct PlanInfo {
    pub guid: u128,
    pub name: String,
    pub is_active: bool,
}

impl PlanInfo {
    pub fn label(&self) -> String {
        if self.is_active { format!("{} (active)", self.name) } else { self.name.clone() }
    }
}

#[cfg(windows)]
mod imp {
    use super::{BasePlan, PlanInfo, TweakResult};
    use windows::Win32::Foundation::{ERROR_NO_MORE_ITEMS, HLOCAL, LocalFree, WIN32_ERROR};
    use windows::Win32::System::Power::{
        ACCESS_SCHEME, PowerDeleteScheme, PowerDuplicateScheme, PowerEnumerate, PowerGetActiveScheme,
        PowerReadFriendlyName, PowerSetActiveScheme, PowerWriteFriendlyName,
    };
    use windows::core::GUID;

    fn base_scheme(plan: BasePlan) -> GUID {
        GUID::from_u128(match plan {
            BasePlan::PowerSaver => 0xa1841308_3541_4fab_bc81_f71556f20b4a,
            BasePlan::Balanced => 0x381b4222_f694_41f0_9685_ff5bb260df2e,
            BasePlan::HighPerformance => 0x8c5e7fda_e8bf_4a96_9a85_a6e23a8c635c,
            BasePlan::UltimatePerformance => 0xe9a42b02_d5df_448d_aa00_03f14749eb61,
        })
    }

    /// Copies a GUID that powrprof allocated with LocalAlloc, then frees it.
    unsafe fn take_guid(ptr: *mut GUID) -> GUID {
        // SAFETY: the caller passes a pointer powrprof just returned successfully.
        let guid = unsafe { *ptr };
        // SAFETY: allocated by powrprof with LocalAlloc; freed exactly once.
        unsafe { LocalFree(Some(HLOCAL(ptr.cast()))) };
        guid
    }

    pub fn list() -> TweakResult<Vec<PlanInfo>> {
        let active = active_scheme()?;
        let mut plans = Vec::new();
        let mut index = 0;
        loop {
            let mut guid = GUID::zeroed();
            let mut size = size_of::<GUID>() as u32;
            // SAFETY: `guid` is a 16-byte buffer and `size` says so.
            let status = unsafe {
                PowerEnumerate(
                    None,
                    None,
                    None,
                    ACCESS_SCHEME,
                    index,
                    Some(&mut guid as *mut GUID as *mut u8),
                    &mut size,
                )
            };
            if status == ERROR_NO_MORE_ITEMS {
                break;
            }
            if status != WIN32_ERROR(0) {
                return Err(format!("Could not enumerate power plans (error {}).", status.0));
            }
            plans.push(PlanInfo { guid: guid.to_u128(), name: friendly_name(&guid), is_active: guid == active });
            index += 1;
        }
        Ok(plans)
    }

    fn active_scheme() -> TweakResult<GUID> {
        let mut ptr: *mut GUID = std::ptr::null_mut();
        // SAFETY: on success `ptr` receives a LocalAlloc'd GUID, which `take_guid` frees.
        let status = unsafe { PowerGetActiveScheme(None, &mut ptr) };
        if status != WIN32_ERROR(0) {
            return Err(format!("Could not read the active power plan (error {}).", status.0));
        }
        Ok(unsafe { take_guid(ptr) })
    }

    /// Duplicates a base scheme, renames the copy, and makes it active.
    pub fn create_from_base(base: BasePlan, name: &str) -> TweakResult {
        let source = base_scheme(base);
        let mut ptr: *mut GUID = std::ptr::null_mut();
        // SAFETY: on success `ptr` receives a LocalAlloc'd GUID, which `take_guid` frees.
        let status = unsafe { PowerDuplicateScheme(None, &source, &mut ptr) };
        if status != WIN32_ERROR(0) {
            return Err(format!("Could not create the power plan (error {}).", status.0));
        }
        let new_guid = unsafe { take_guid(ptr) };

        // The buffer is the UTF-16LE name including its terminator, as a byte slice.
        let name_bytes: Vec<u8> = name.encode_utf16().chain(std::iter::once(0)).flat_map(u16::to_le_bytes).collect();
        // SAFETY: plain value arguments and a byte slice.
        let status = unsafe { PowerWriteFriendlyName(None, &new_guid, None, None, &name_bytes) };
        if status != WIN32_ERROR(0) {
            return Err(format!("The power plan was created, but could not be renamed (error {}).", status.0));
        }

        // SAFETY: plain value arguments.
        let status = unsafe { PowerSetActiveScheme(None, Some(&new_guid)) };
        if status != WIN32_ERROR(0) {
            return Err(format!("The power plan was created, but could not be activated (error {}).", status.0));
        }
        Ok(())
    }

    /// Deletes a power plan. Windows refuses to delete the currently active plan.
    pub fn delete(guid: u128) -> TweakResult {
        let scheme = GUID::from_u128(guid);
        // SAFETY: plain value arguments.
        let status = unsafe { PowerDeleteScheme(None, &scheme) };
        match status.0 {
            0 => Ok(()),
            5 => Err(crate::tweaks::ACCESS_DENIED.to_owned()),
            code => Err(format!(
                "Could not delete the power plan (error {code}). It may be the active plan - switch to another plan first."
            )),
        }
    }

    fn friendly_name(scheme: &GUID) -> String {
        let fallback = || format!("{scheme:?}").to_lowercase();
        let mut size = 0u32;
        // SAFETY: a null buffer asks for the required size.
        let _ = unsafe { PowerReadFriendlyName(None, Some(scheme), None, None, None, &mut size) };
        if size == 0 {
            return fallback();
        }
        let mut buffer = vec![0u8; size as usize];
        // SAFETY: `buffer` is `size` bytes long.
        let status =
            unsafe { PowerReadFriendlyName(None, Some(scheme), None, None, Some(buffer.as_mut_ptr()), &mut size) };
        if status != WIN32_ERROR(0) {
            return fallback();
        }
        let units: Vec<u16> =
            buffer.chunks_exact(2).map(|b| u16::from_le_bytes([b[0], b[1]])).take_while(|&u| u != 0).collect();
        String::from_utf16_lossy(&units)
    }
}

#[cfg(not(windows))]
mod imp {
    use super::{BasePlan, PlanInfo, TweakResult};
    use crate::tweaks::UNSUPPORTED;

    pub fn list() -> TweakResult<Vec<PlanInfo>> {
        Err(UNSUPPORTED.to_owned())
    }
    pub fn create_from_base(_: BasePlan, _: &str) -> TweakResult {
        Err(UNSUPPORTED.to_owned())
    }
    pub fn delete(_: u128) -> TweakResult {
        Err(UNSUPPORTED.to_owned())
    }
}

pub use imp::{create_from_base, delete, list};
