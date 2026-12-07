//! Creates a System Restore point (replaces RestorePoint_Apply.exe + restorepointhelper.ps1).

use std::time::Duration;

use super::TweakResult;
use super::process::{self, RunError};

const SCRIPT: &str = r#"$key = 'HKLM:\Software\Microsoft\Windows NT\CurrentVersion\SystemRestore'
$failed = $false
# Windows normally allows one restore point per 24h; lift the limit just for this call.
Set-ItemProperty -Path $key -Name SystemRestorePointCreationFrequency -Value 0 -Type DWord -Force
try {
    Checkpoint-Computer -Description 'KASPAR Restore Point' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop
} catch {
    [Console]::Error.WriteLine("Failed to create restore point: $_")
    $failed = $true
} finally {
    Set-ItemProperty -Path $key -Name SystemRestorePointCreationFrequency -Value 1440 -Type DWord -Force
}
if ($failed) { exit 1 }
"#;

pub fn create() -> TweakResult {
    let mut cmd = process::hidden("powershell.exe");
    cmd.args(["-NoProfile", "-NonInteractive", "-EncodedCommand", &encode_command(SCRIPT)]);

    let (status, stderr) = match process::run_with_timeout(cmd, Duration::from_secs(60)) {
        Ok(out) => out,
        Err(RunError::TimedOut) => return Err("Restore point creation timed out.".to_owned()),
        Err(RunError::Start(e)) => return Err(format!("Could not start PowerShell: {e}")),
    };

    if status.success() {
        return Ok(());
    }
    let message = stderr.trim();
    Err(if message.is_empty() {
        format!("PowerShell exited with code {}", status.code().unwrap_or(-1))
    } else {
        message.to_owned()
    })
}

/// `-EncodedCommand` takes base64 of the UTF-16LE script text.
fn encode_command(script: &str) -> String {
    let bytes: Vec<u8> = script.encode_utf16().flat_map(u16::to_le_bytes).collect();
    base64(&bytes)
}

fn base64(bytes: &[u8]) -> String {
    const ALPHABET: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::with_capacity(bytes.len().div_ceil(3) * 4);
    for chunk in bytes.chunks(3) {
        let n = (u32::from(chunk[0]) << 16)
            | (u32::from(*chunk.get(1).unwrap_or(&0)) << 8)
            | u32::from(*chunk.get(2).unwrap_or(&0));
        for i in 0..4 {
            if i <= chunk.len() {
                out.push(ALPHABET[(n >> (18 - 6 * i) & 63) as usize] as char);
            } else {
                out.push('=');
            }
        }
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn base64_matches_known_vectors() {
        assert_eq!(base64(b""), "");
        assert_eq!(base64(b"f"), "Zg==");
        assert_eq!(base64(b"fo"), "Zm8=");
        assert_eq!(base64(b"foo"), "Zm9v");
        assert_eq!(base64(b"foobar"), "Zm9vYmFy");
    }

    #[test]
    fn encoded_command_is_utf16le() {
        // Same as .NET's Convert.ToBase64String(Encoding.Unicode.GetBytes("ab")).
        assert_eq!(encode_command("ab"), "YQBiAA==");
    }
}
