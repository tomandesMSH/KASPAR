//! The interactive tweaks' dialogs (ported from `src/KASPAR/Dialogs`) and the plumbing that lets
//! async code `.await` a dialog the way the C# code awaited `ContentDialog.ShowAsync()`.

use std::cell::{Cell, RefCell};
use std::rc::Rc;

use futures::channel::oneshot;
use slint::{ComponentHandle, ModelRc, SharedString, VecModel};

use crate::MainWindow;
use crate::catalog::DialogKind;
use crate::runner::{ScriptResult, on_worker};
use crate::tweaks::countries::{self, CountryRegion};
use crate::tweaks::power_plan::{self, BasePlan};
use crate::tweaks::shutdown_flyout::{self, Mode};
use crate::tweaks::{local_account, region};

pub struct DialogHost {
    ui: slint::Weak<MainWindow>,
    /// Completed with `true` for the primary button, `false` for close/cancel.
    pending: RefCell<Option<oneshot::Sender<bool>>>,
    /// Country indexes behind the region suggestions currently shown.
    region_hits: RefCell<Vec<usize>>,
    region_selected: Cell<Option<usize>>,
}

impl DialogHost {
    pub fn new(ui: &MainWindow) -> Self {
        Self {
            ui: ui.as_weak(),
            pending: RefCell::new(None),
            region_hits: RefCell::new(Vec::new()),
            region_selected: Cell::new(None),
        }
    }

    fn ui(&self) -> MainWindow {
        self.ui.upgrade().expect("main window is alive while dialogs run")
    }

    /// Opens `name` and waits until it is confirmed (`true`) or dismissed (`false`).
    async fn show(&self, name: &str) -> bool {
        let (tx, rx) = oneshot::channel();
        // A dialog replaced before it was answered counts as cancelled.
        if let Some(previous) = self.pending.replace(Some(tx)) {
            let _ = previous.send(false);
        }
        self.ui().set_dialog(name.into());
        rx.await.unwrap_or(false)
    }

    fn complete(&self, confirmed: bool) {
        self.ui().set_dialog(SharedString::default());
        if let Some(tx) = self.pending.take() {
            let _ = tx.send(confirmed);
        }
    }

    /// Keeps the dialog open on invalid input instead of closing it with nothing to show for it.
    fn validate(&self) -> bool {
        let ui = self.ui();
        match ui.get_dialog().as_str() {
            "local-account" => {
                let missing = ui.get_account_username().trim().is_empty();
                ui.set_account_username_missing(missing);
                !missing
            }
            "power-create" => {
                let missing = ui.get_power_name().trim().is_empty();
                ui.set_power_name_missing(missing);
                !missing
            }
            "region" => {
                let missing = self.region_selected.get().is_none();
                ui.set_region_missing(missing);
                !missing
            }
            _ => true,
        }
    }

    /// A plain message box. Returns whether the primary button was chosen.
    pub async fn message(&self, title: &str, body: &str, primary: &str, close: &str) -> bool {
        let ui = self.ui();
        ui.set_message_title(title.into());
        ui.set_message_body(body.into());
        ui.set_message_primary(primary.into());
        ui.set_message_close(close.into());
        ui.set_message_progress(-1.0);
        self.show("message").await
    }

    /// Shows the dialog(s) for an interactive tweak and applies it. `None` if the user cancelled.
    pub async fn run(&self, kind: DialogKind) -> Option<ScriptResult> {
        match kind {
            DialogKind::LocalAccount => self.local_account().await,
            DialogKind::PowerPlan => self.power_plan().await,
            DialogKind::DeviceSetupRegion => self.device_setup_region().await,
            DialogKind::ShutdownFlyout => self.shutdown_flyout().await,
        }
    }

    async fn local_account(&self) -> Option<ScriptResult> {
        let ui = self.ui();
        ui.set_account_username("".into());
        ui.set_account_password("".into());
        ui.set_account_admin(false);
        ui.set_account_username_missing(false);
        if !self.show("local-account").await {
            return None;
        }

        let username = ui.get_account_username().trim().to_owned();
        let password = ui.get_account_password().to_string();
        let as_admin = ui.get_account_admin();
        ui.set_account_password("".into());

        let name = username.clone();
        let result = on_worker(move || local_account::create(&name, &password, as_admin)).await.and_then(|r| r);
        Some(ScriptResult::from_result(
            result,
            if as_admin {
                format!("\"{username}\" was created as an administrator.")
            } else {
                format!("\"{username}\" was created as a standard user.")
            },
        ))
    }

    async fn power_plan(&self) -> Option<ScriptResult> {
        let ui = self.ui();
        ui.set_power_action(0);
        if !self.show("power-action").await {
            return None;
        }
        if ui.get_power_action() == 0 { self.power_plan_create().await } else { self.power_plan_delete().await }
    }

    async fn power_plan_create(&self) -> Option<ScriptResult> {
        let ui = self.ui();
        ui.set_power_base(1);
        ui.set_power_name("".into());
        ui.set_power_name_missing(false);
        if !self.show("power-create").await {
            return None;
        }

        let base = match ui.get_power_base() {
            0 => BasePlan::PowerSaver,
            1 => BasePlan::Balanced,
            2 => BasePlan::HighPerformance,
            _ => BasePlan::UltimatePerformance,
        };
        let name = ui.get_power_name().trim().to_owned();
        let plan_name = name.clone();
        let result = on_worker(move || power_plan::create_from_base(base, &plan_name)).await.and_then(|r| r);
        Some(ScriptResult::from_result(result, format!("\"{name}\" was created and set as the active plan.")))
    }

    async fn power_plan_delete(&self) -> Option<ScriptResult> {
        let plans = match on_worker(power_plan::list).await.and_then(|r| r) {
            Ok(plans) if plans.is_empty() => return Some(ScriptResult::failed("No power plans were found.")),
            Ok(plans) => plans,
            Err(message) => return Some(ScriptResult::failed(message)),
        };

        let ui = self.ui();
        let labels: Vec<SharedString> = plans.iter().map(|p| p.label().into()).collect();
        ui.set_power_plans(ModelRc::new(VecModel::from(labels)));
        ui.set_power_plan_index(0);
        if !self.show("power-delete").await {
            return None;
        }

        let plan = plans.get(ui.get_power_plan_index() as usize)?.clone();
        let guid = plan.guid;
        let result = on_worker(move || power_plan::delete(guid)).await.and_then(|r| r);
        Some(ScriptResult::from_result(result, format!("\"{}\" was deleted.", plan.name)))
    }

    async fn device_setup_region(&self) -> Option<ScriptResult> {
        let ui = self.ui();
        ui.set_region_query("".into());
        ui.set_region_missing(false);
        ui.set_region_suggestions(ModelRc::default());
        self.region_hits.borrow_mut().clear();
        self.region_selected.set(None);
        if !self.show("region").await {
            return None;
        }

        let country: CountryRegion = countries::ALL[self.region_selected.get()?];
        let result = on_worker(move || region::apply(&country)).await.and_then(|r| r);
        Some(ScriptResult::from_result(
            result,
            format!("Region set to {}. Some apps may need a sign-out/restart to see it.", country.name),
        ))
    }

    fn region_search(&self, query: &str) {
        let hits = region::search(query);
        let names: Vec<SharedString> = hits.iter().map(|&i| countries::ALL[i].name.into()).collect();
        *self.region_hits.borrow_mut() = hits;
        self.region_selected.set(None);
        self.ui().set_region_suggestions(ModelRc::new(VecModel::from(names)));
    }

    fn region_pick(&self, index: usize) {
        let Some(&country) = self.region_hits.borrow().get(index) else { return };
        self.region_selected.set(Some(country));
        let ui = self.ui();
        ui.set_region_query(countries::ALL[country].name.into());
        ui.set_region_suggestions(ModelRc::default());
        ui.set_region_missing(false);
    }

    async fn shutdown_flyout(&self) -> Option<ScriptResult> {
        let current = on_worker(shutdown_flyout::current).await.ok().flatten();
        let ui = self.ui();
        ui.set_shutdown_mode(match current {
            Some(Mode::UpdatesForced) => 1,
            Some(Mode::UpdatesHidden) => 2,
            Some(Mode::UpdatesOptional) | None => 0,
        });
        if !self.show("shutdown").await {
            return None;
        }

        let mode = match ui.get_shutdown_mode() {
            0 => Mode::UpdatesOptional,
            1 => Mode::UpdatesForced,
            _ => Mode::UpdatesHidden,
        };
        let result = on_worker(move || shutdown_flyout::set(mode)).await.and_then(|r| r);
        Some(ScriptResult::from_result(result, "Power menu options updated."))
    }
}

pub fn wire(ui: &MainWindow, host: &Rc<DialogHost>) {
    {
        let host = host.clone();
        ui.on_dialog_primary(move || {
            if host.validate() {
                host.complete(true);
            }
        });
    }
    {
        let host = host.clone();
        ui.on_dialog_close(move || host.complete(false));
    }
    {
        let host = host.clone();
        ui.on_region_search(move |text| host.region_search(&text));
    }
    {
        let host = host.clone();
        ui.on_region_pick(move |index| host.region_pick(index as usize));
    }
}
