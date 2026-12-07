//! Changes the user region and (if elevated) the device setup region (replaces DeviceSetupRegion.exe).

use super::countries::CountryRegion;
use super::registry::{self, Hive, RegData, View};
use super::{TweakResult, describe_io, is_access_denied};

const USER_GEO_PATH: &str = r"Control Panel\International\Geo";
const DEVICE_REGION_PATH: &str = r"SOFTWARE\Microsoft\Windows\CurrentVersion\Control Panel\DeviceRegion";

pub fn apply(country: &CountryRegion) -> TweakResult {
    // Windows stores both values as strings, even though Nation is numeric.
    let nation = country.nation_id.to_string();
    registry::set_value(Hive::CurrentUser, View::Default, USER_GEO_PATH, "Name", RegData::Str(country.abbreviation))
        .map_err(|e| describe_io(&e))?;
    registry::set_value(Hive::CurrentUser, View::Default, USER_GEO_PATH, "Nation", RegData::Str(&nation))
        .map_err(|e| describe_io(&e))?;

    // The user region above already applied; only the device setup region needs admin rights,
    // so "access denied" here is ignored, same caveat the old script printed.
    match registry::delete_value(Hive::LocalMachine, View::Default, DEVICE_REGION_PATH, "DeviceRegion") {
        Err(e) if !is_access_denied(&e) => Err(describe_io(&e)),
        _ => Ok(()),
    }
}

/// Case-insensitive substring search over country names, like the WinUI AutoSuggestBox did. At most 15 hits.
pub fn search(query: &str) -> Vec<usize> {
    let query = query.trim().to_lowercase();
    if query.is_empty() {
        return Vec::new();
    }
    super::countries::ALL
        .iter()
        .enumerate()
        .filter(|(_, c)| c.name.to_lowercase().contains(&query))
        .map(|(i, _)| i)
        .take(15)
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::tweaks::countries::ALL;

    #[test]
    fn search_is_case_insensitive_and_capped() {
        let hits = search("IRE");
        assert!(hits.iter().any(|&i| ALL[i].name == "Ireland"));
        assert!(search("a").len() <= 15);
        assert!(search("   ").is_empty());
    }
}
