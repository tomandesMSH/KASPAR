//! Registry primitives and the declarative [`RegistryTweak`] (replaces the old winreg-based Python scripts).

use std::io;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Hive {
    CurrentUser,
    LocalMachine,
}

/// Which registry view to open. `Default` matches .NET's `RegistryView.Default`: the process's own bitness.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum View {
    Default,
    Registry64,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RegData<'a> {
    Dword(u32),
    Str(&'a str),
}

/// One registry value a tweak owns. A `revert` of `None` means "delete the value on revert".
#[derive(Debug, Clone, Copy)]
pub struct RegValue {
    pub hive: Hive,
    pub path: &'static str,
    pub name: &'static str,
    pub value: RegData<'static>,
    pub revert: Option<RegData<'static>>,
}

impl RegValue {
    pub const fn dword(hive: Hive, path: &'static str, name: &'static str, value: u32, revert: Option<u32>) -> Self {
        let revert = match revert {
            Some(v) => Some(RegData::Dword(v)),
            None => None,
        };
        Self { hive, path, name, value: RegData::Dword(value), revert }
    }

    pub const fn string(
        hive: Hive,
        path: &'static str,
        name: &'static str,
        value: &'static str,
        revert: Option<&'static str>,
    ) -> Self {
        let revert = match revert {
            Some(v) => Some(RegData::Str(v)),
            None => None,
        };
        Self { hive, path, name, value: RegData::Str(value), revert }
    }
}

/// A tweak made of plain registry writes.
pub struct RegistryTweak(pub &'static [RegValue]);

impl RegistryTweak {
    pub fn apply(&self) -> io::Result<()> {
        for v in self.0 {
            set_value(v.hive, View::Default, v.path, v.name, v.value)?;
        }
        Ok(())
    }

    pub fn revert(&self) -> io::Result<()> {
        for v in self.0 {
            match v.revert {
                Some(data) => set_value(v.hive, View::Default, v.path, v.name, data)?,
                None => delete_value(v.hive, View::Default, v.path, v.name)?,
            }
        }
        Ok(())
    }
}

#[cfg(windows)]
mod imp {
    use super::{Hive, RegData, View};
    use std::io;
    use winreg::RegKey;
    use winreg::enums::{HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_ALL_ACCESS, KEY_READ, KEY_WOW64_64KEY};

    fn root(hive: Hive) -> RegKey {
        RegKey::predef(match hive {
            Hive::CurrentUser => HKEY_CURRENT_USER,
            Hive::LocalMachine => HKEY_LOCAL_MACHINE,
        })
    }

    fn flags(view: View, access: u32) -> u32 {
        match view {
            View::Default => access,
            View::Registry64 => access | KEY_WOW64_64KEY,
        }
    }

    fn is_not_found(e: &io::Error) -> bool {
        e.kind() == io::ErrorKind::NotFound
    }

    /// Creates the key if needed, like .NET's `CreateSubKey(path, writable: true)`.
    pub fn set_value(hive: Hive, view: View, path: &str, name: &str, data: RegData<'_>) -> io::Result<()> {
        let (key, _) = root(hive).create_subkey_with_flags(path, flags(view, KEY_ALL_ACCESS))?;
        match data {
            RegData::Dword(v) => key.set_value(name, &v),
            RegData::Str(s) => key.set_value(name, &s),
        }
    }

    /// Missing key or value is not an error.
    pub fn delete_value(hive: Hive, view: View, path: &str, name: &str) -> io::Result<()> {
        let key = match root(hive).open_subkey_with_flags(path, flags(view, KEY_ALL_ACCESS)) {
            Ok(key) => key,
            Err(e) if is_not_found(&e) => return Ok(()),
            Err(e) => return Err(e),
        };
        match key.delete_value(name) {
            Err(e) if is_not_found(&e) => Ok(()),
            other => other,
        }
    }

    /// Deletes a key without subkeys; a missing key is not an error.
    pub fn delete_key(hive: Hive, path: &str) -> io::Result<()> {
        match root(hive).delete_subkey(path) {
            Err(e) if is_not_found(&e) => Ok(()),
            other => other,
        }
    }

    pub fn get_dword(hive: Hive, view: View, path: &str, name: &str) -> io::Result<Option<u32>> {
        let key = match root(hive).open_subkey_with_flags(path, flags(view, KEY_READ)) {
            Ok(key) => key,
            Err(e) if is_not_found(&e) => return Ok(None),
            Err(e) => return Err(e),
        };
        match key.get_value::<u32, _>(name) {
            Ok(v) => Ok(Some(v)),
            // Missing value, or a value of another type: Windows "has not been told either way".
            Err(_) => Ok(None),
        }
    }
}

#[cfg(not(windows))]
mod imp {
    use super::{Hive, RegData, View};
    use std::io;

    fn unsupported<T>() -> io::Result<T> {
        Err(io::Error::new(io::ErrorKind::Unsupported, crate::tweaks::UNSUPPORTED))
    }

    pub fn set_value(_: Hive, _: View, _: &str, _: &str, _: RegData<'_>) -> io::Result<()> {
        unsupported()
    }
    pub fn delete_value(_: Hive, _: View, _: &str, _: &str) -> io::Result<()> {
        unsupported()
    }
    pub fn delete_key(_: Hive, _: &str) -> io::Result<()> {
        unsupported()
    }
    pub fn get_dword(_: Hive, _: View, _: &str, _: &str) -> io::Result<Option<u32>> {
        unsupported()
    }
}

pub use imp::{delete_key, delete_value, get_dword, set_value};
