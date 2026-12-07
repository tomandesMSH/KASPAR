//! Sets the default capture device's volume and unmutes it (replaces the pycaw-based Python scripts).

use super::TweakResult;

#[cfg(windows)]
pub fn set_volume(level: f32) -> TweakResult {
    use windows::Win32::Media::Audio::Endpoints::IAudioEndpointVolume;
    use windows::Win32::Media::Audio::{IMMDeviceEnumerator, MMDeviceEnumerator, eCapture, eMultimedia};
    use windows::Win32::System::Com::{
        CLSCTX_ALL, COINIT_MULTITHREADED, CoCreateInstance, CoInitializeEx, CoUninitialize,
    };

    // Tweaks run on a worker thread; make sure COM is up on it. S_OK/S_FALSE need a matching uninit,
    // RPC_E_CHANGED_MODE (thread already initialised differently) does not.
    // SAFETY: plain COM initialisation for this thread.
    let init = unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) };

    let result = (|| -> windows::core::Result<()> {
        // SAFETY: standard COM calls; every interface is released when it drops.
        unsafe {
            let enumerator: IMMDeviceEnumerator = CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL)?;
            let device = enumerator.GetDefaultAudioEndpoint(eCapture, eMultimedia)?;
            let volume: IAudioEndpointVolume = device.Activate(CLSCTX_ALL, None)?;
            volume.SetMasterVolumeLevelScalar(level, std::ptr::null())?;
            volume.SetMute(false, std::ptr::null())?;
        }
        Ok(())
    })();

    if init.is_ok() {
        // SAFETY: balances the successful CoInitializeEx above.
        unsafe { CoUninitialize() };
    }
    result.map_err(|e| format!("Could not change the microphone volume: {}", e.message()))
}

#[cfg(not(windows))]
pub fn set_volume(_level: f32) -> TweakResult {
    Err(super::UNSUPPORTED.to_owned())
}
