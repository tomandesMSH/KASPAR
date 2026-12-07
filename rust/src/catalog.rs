//! The tweak catalog, ported from `src/KASPAR/Models/ScriptCatalog.cs`.

use crate::tweaks::{library, mic};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Tag {
    Safe,
    Moderate,
    #[allow(dead_code)] // no tweak uses it yet; kept so the UI's three tag colors stay defined
    Advanced,
}

impl Tag {
    pub fn label(self) -> &'static str {
        match self {
            Tag::Safe => "safe",
            Tag::Moderate => "moderate",
            Tag::Advanced => "advanced",
        }
    }

    pub fn color(self) -> slint::Color {
        match self {
            Tag::Safe => slint::Color::from_rgb_u8(0x04, 0xA2, 0xCC),
            Tag::Moderate => slint::Color::from_rgb_u8(0xFF, 0xC8, 0x00),
            Tag::Advanced => slint::Color::from_rgb_u8(0xFF, 0x4D, 0x6D),
        }
    }
}

pub type Action = fn() -> Result<(), String>;

/// Entries that collect input first open one of these instead of running straight away.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum DialogKind {
    LocalAccount,
    PowerPlan,
    DeviceSetupRegion,
    ShutdownFlyout,
}

#[derive(Debug, Clone, Copy)]
pub enum Kind {
    Tweak { apply: Action, revert: Option<Action> },
    Interactive(DialogKind),
}

#[derive(Debug)]
pub struct Script {
    pub name: &'static str,
    pub description: &'static str,
    pub tag: Tag,
    pub kind: Kind,
}

impl Script {
    pub fn revert(&self) -> Option<Action> {
        match self.kind {
            Kind::Tweak { revert, .. } => revert,
            Kind::Interactive(_) => None,
        }
    }
}

pub struct Category {
    pub name: &'static str,
    pub scripts: &'static [Script],
}

macro_rules! reg_tweak {
    ($tweak:path) => {
        Kind::Tweak {
            apply: || $tweak.apply().map_err(|e| crate::tweaks::describe_io(&e)),
            revert: Some(|| $tweak.revert().map_err(|e| crate::tweaks::describe_io(&e))),
        }
    };
}

pub static CATEGORIES: &[Category] = &[
    Category {
        name: "Privacy & Ads",
        scripts: &[
            Script {
                name: "Disable Advertisement ID",
                description: "Stops Windows from using your ad targeting ID",
                tag: Tag::Safe,
                kind: reg_tweak!(library::ADVERTISEMENT_ID),
            },
            Script {
                name: "Remove Start Menu Ads",
                description: "Remove sponsored app suggestions in Start menu",
                tag: Tag::Safe,
                kind: reg_tweak!(library::START_ADS),
            },
            Script {
                name: "Disable Dynamic Search",
                description: "Disables News/Articles in Start and Search",
                tag: Tag::Safe,
                kind: reg_tweak!(library::DYNAMIC_SEARCH),
            },
            Script {
                name: "Local Account Setup",
                description: "Helps you create a local account",
                tag: Tag::Moderate,
                kind: Kind::Interactive(DialogKind::LocalAccount),
            },
        ],
    },
    Category {
        name: "UI & Shell Tweaks",
        scripts: &[
            Script {
                name: "Classic Right-Click Menu",
                description: "Restores the full context menu (Win10)",
                tag: Tag::Safe,
                kind: Kind::Tweak {
                    apply: library::classic_rclick_apply,
                    revert: Some(library::classic_rclick_revert),
                },
            },
            Script {
                name: "Detailed Shutdown",
                description: "Shows you whats happening on shutdown",
                tag: Tag::Safe,
                kind: reg_tweak!(library::DETAILED_SHUTDOWN),
            },
            Script {
                name: "Enable End Task",
                description: "Adds End Task option to taskbar",
                tag: Tag::Safe,
                kind: reg_tweak!(library::END_TASK),
            },
            Script {
                name: "Remove Drop File prompt",
                description: "Disable drag-and-drop window",
                tag: Tag::Safe,
                kind: reg_tweak!(library::DROP_FILE_REMOVE),
            },
            Script {
                name: "Disable Sticky Keys Shortcut",
                description: "Stops the Shift x5 popup from enabling Sticky Keys",
                tag: Tag::Safe,
                kind: reg_tweak!(library::STICKY_KEYS_HOTKEY),
            },
        ],
    },
    Category {
        name: "System & Performance",
        scripts: &[
            Script {
                name: "Power Plan Manager",
                description: "Switch to high-performance or battery saver anytime",
                tag: Tag::Safe,
                kind: Kind::Interactive(DialogKind::PowerPlan),
            },
            Script {
                name: "Device Setup Region",
                description: "Bypass region-locked Windows features",
                tag: Tag::Moderate,
                kind: Kind::Interactive(DialogKind::DeviceSetupRegion),
            },
            Script {
                name: "Local Search Only",
                description: "Restrict Windows Search to local files only",
                tag: Tag::Safe,
                kind: reg_tweak!(library::LOCAL_SEARCH),
            },
            Script {
                name: "Shutdown & Don't Update",
                description: "Control whether Windows forces updates on shutdown",
                tag: Tag::Moderate,
                kind: Kind::Interactive(DialogKind::ShutdownFlyout),
            },
            Script {
                name: "Remove ask Copilot",
                description: "Removes the \"Ask Copilot\" option from the context menu.",
                tag: Tag::Safe,
                kind: reg_tweak!(library::ASK_COPILOT),
            },
            Script {
                name: "Max Microphone Volume",
                description: "Sets your microphone volume to 100% and unmutes it",
                tag: Tag::Safe,
                kind: Kind::Tweak { apply: || mic::set_volume(1.0), revert: Some(|| mic::set_volume(0.0)) },
            },
        ],
    },
];
