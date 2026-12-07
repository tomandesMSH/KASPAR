//! Creates local Windows accounts via netapi32 (replaces LocalAccount.exe, which shelled out to `net user`).

use super::TweakResult;

#[cfg(windows)]
pub fn create(username: &str, password: &str, as_admin: bool) -> TweakResult {
    use windows::Win32::NetworkManagement::NetManagement::{
        LOCALGROUP_MEMBERS_INFO_3, NetLocalGroupAddMembers, NetUserAdd, UF_SCRIPT, USER_INFO_1, USER_PRIV_USER,
    };
    use windows::core::{PCWSTR, PWSTR, w};

    let mut name = wide(username);
    let mut pass = wide(password);

    let info = USER_INFO_1 {
        usri1_name: PWSTR(name.as_mut_ptr()),
        usri1_password: PWSTR(pass.as_mut_ptr()),
        usri1_password_age: 0,
        usri1_priv: USER_PRIV_USER,
        usri1_home_dir: PWSTR::null(),
        usri1_comment: PWSTR::null(),
        usri1_flags: UF_SCRIPT,
        usri1_script_path: PWSTR::null(),
    };

    let mut param_error = 0u32;
    // SAFETY: `info` and the strings it points to outlive the call.
    let status = unsafe { NetUserAdd(PCWSTR::null(), 1, &info as *const _ as *const u8, Some(&mut param_error)) };
    if status != 0 {
        return Err(describe_user_error(status, param_error));
    }

    if !as_admin {
        return Ok(());
    }

    let member = LOCALGROUP_MEMBERS_INFO_3 { lgrmi3_domainandname: PWSTR(name.as_mut_ptr()) };
    // SAFETY: `member` and `name` outlive the call; one entry is passed.
    let status = unsafe {
        NetLocalGroupAddMembers(PCWSTR::null(), w!("Administrators"), 3, &member as *const _ as *const u8, 1)
    };
    if status != 0 {
        return Err(format!(
            "The account was created, but could not be added to Administrators: {}",
            describe_group_error(status)
        ));
    }
    Ok(())
}

#[cfg(not(windows))]
pub fn create(_username: &str, _password: &str, _as_admin: bool) -> TweakResult {
    Err(super::UNSUPPORTED.to_owned())
}

#[cfg(windows)]
fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

#[cfg_attr(not(windows), allow(dead_code))]
fn describe_user_error(status: u32, param_error: u32) -> String {
    match status {
        5 => super::ACCESS_DENIED.to_owned(),
        2224 => "An account with that username already exists.".to_owned(),
        2202 => "That username is not valid.".to_owned(),
        2245 => "That password does not meet this computer's password policy.".to_owned(),
        87 => format!("Invalid account details (field #{param_error})."),
        _ => format!("Could not create the account (NetUserAdd error {status})."),
    }
}

#[cfg_attr(not(windows), allow(dead_code))]
fn describe_group_error(status: u32) -> String {
    match status {
        5 => "access denied.".to_owned(),
        1378 => "the account is already an administrator.".to_owned(),
        1376 => "the Administrators group does not exist on this computer.".to_owned(),
        _ => format!("NetLocalGroupAddMembers error {status}."),
    }
}
