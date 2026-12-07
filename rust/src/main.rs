// No console window in release builds.
#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod catalog;
mod dialogs;
mod platform;
mod runner;
mod tweaks;
mod update;

use std::rc::Rc;
use std::time::{Duration, Instant};

use futures::FutureExt;
use slint::{ComponentHandle, Model, ModelRc, SharedString, VecModel};

use catalog::{CATEGORIES, Kind, Script};
use runner::{ScriptResult, run_tweak, sleep};

slint::include_modules!();

const SPLASH_MIN: Duration = Duration::from_millis(1500);

/// Line colors in the progress log.
#[derive(Clone, Copy)]
pub enum LineStyle {
    Running = 0,
    Ok = 1,
    Error = 2,
    Done = 3,
}

/// The selection state behind the cards: one model per category, so a toggle only touches one row.
struct Selection {
    models: Vec<Rc<VecModel<CardData>>>,
}

impl Selection {
    fn new() -> Self {
        let models = CATEGORIES
            .iter()
            .map(|category| {
                Rc::new(VecModel::from(
                    category
                        .scripts
                        .iter()
                        .map(|s| CardData {
                            name: s.name.into(),
                            description: s.description.into(),
                            tag: s.tag.label().into(),
                            tag_color: s.tag.color(),
                            selected: false,
                        })
                        .collect::<Vec<_>>(),
                ))
            })
            .collect();
        Self { models }
    }

    fn categories_model(&self) -> ModelRc<CategoryData> {
        let rows: Vec<CategoryData> = CATEGORIES
            .iter()
            .zip(&self.models)
            .map(|(category, model)| CategoryData { name: category.name.into(), cards: ModelRc::from(model.clone()) })
            .collect();
        ModelRc::new(VecModel::from(rows))
    }

    fn toggle(&self, category: usize, card: usize) {
        let model = &self.models[category];
        if let Some(mut data) = model.row_data(card) {
            data.selected = !data.selected;
            model.set_row_data(card, data);
        }
    }

    fn set_all(&self, selected: bool) {
        for model in &self.models {
            for i in 0..model.row_count() {
                let mut data = model.row_data(i).expect("row in range");
                if data.selected != selected {
                    data.selected = selected;
                    model.set_row_data(i, data);
                }
            }
        }
    }

    /// The selected scripts, in catalog order.
    fn selected(&self) -> Vec<&'static Script> {
        CATEGORIES
            .iter()
            .zip(&self.models)
            .flat_map(|(category, model)| {
                category.scripts.iter().enumerate().filter(|(i, _)| model.row_data(*i).is_some_and(|d| d.selected))
            })
            .map(|(_, script)| script)
            .collect()
    }
}

fn update_selection_ui(ui: &MainWindow, selection: &Selection) {
    let selected = selection.selected();
    ui.set_selected_count(selected.len() as i32);
    ui.set_can_revert(!selected.is_empty() && selected.iter().all(|s| s.revert().is_some()));
}

/// The run/revert progress dialog: a colored log and a progress bar.
pub struct ProgressDialog {
    ui: slint::Weak<MainWindow>,
    log: Rc<VecModel<LogLine>>,
}

impl ProgressDialog {
    pub fn open(ui: &MainWindow, title: &str) -> Self {
        let log = Rc::new(VecModel::default());
        ui.set_progress_title(title.into());
        ui.set_progress_log(ModelRc::from(log.clone()));
        ui.set_progress_value(0.0);
        ui.set_progress_finished(false);
        ui.set_dialog("progress".into());
        Self { ui: ui.as_weak(), log }
    }

    pub fn add_log(&self, text: impl Into<SharedString>, style: LineStyle) {
        self.log.push(LogLine { text: text.into(), kind: style as i32 });
    }

    pub fn set_progress(&self, percent: usize) {
        if let Some(ui) = self.ui.upgrade() {
            ui.set_progress_value(percent as f32);
        }
    }

    /// Shows the "Done - Close" button.
    pub fn finish(&self) {
        if let Some(ui) = self.ui.upgrade() {
            ui.set_progress_finished(true);
        }
    }
}

fn main() {
    // Must run before anything else - handles Velopack's own install/update lifecycle hooks.
    velopack::VelopackApp::build().run();

    if !platform::is_elevated() && platform::relaunch_as_admin() {
        // The elevated instance takes over; this one just quits.
        return;
    }
    // Otherwise UAC was declined or the relaunch failed: continue non-elevated, with the warning banner.

    let splash = SplashWindow::new().expect("failed to create the splash window");
    let ui = MainWindow::new().expect("failed to create the main window");
    let selection = Rc::new(Selection::new());
    let dialogs = Rc::new(dialogs::DialogHost::new(&ui));

    ui.set_categories(selection.categories_model());
    wire_callbacks(&ui, &selection, &dialogs);

    center_on_screen(&splash);
    splash.show().expect("failed to show the splash window");

    let splash_weak = splash.as_weak();
    let ui_weak = ui.as_weak();
    slint::spawn_local(async move {
        startup_sequence(splash_weak, ui_weak.clone()).await;
        if let Some(ui) = ui_weak.upgrade() {
            ui.set_show_admin_warning(!platform::is_elevated());
            check_for_updates(&ui, &dialogs).await;
        }
    })
    .expect("event loop is available");

    slint::run_event_loop().expect("event loop failed");
}

fn center_on_screen(splash: &SplashWindow) {
    let Some((x, y, width, height)) = platform::primary_work_area() else { return };
    let scale = splash.window().scale_factor();
    let w = (480.0 * scale) as i32;
    let h = (320.0 * scale) as i32;
    splash.window().set_position(slint::PhysicalPosition::new(x + (width - w) / 2, y + (height - h) / 2));
}

async fn startup_sequence(splash: slint::Weak<SplashWindow>, ui: slint::Weak<MainWindow>) {
    let started = Instant::now();
    let steps: [(&str, i32, f32, u64); 3] = [
        ("Loading KASPAR...", 0, -1.0, 400),
        ("Preparing scripts...", 0, 50.0, 400),
        ("Checking for updates...", 0, 75.0, 600),
    ];

    if let Some(s) = splash.upgrade() {
        s.set_version(format!("v{}", env!("CARGO_PKG_VERSION")).into());
    }
    for (step, (status, kind, progress, wait_ms)) in steps.into_iter().enumerate() {
        if let Some(s) = splash.upgrade() {
            s.set_step(step as i32);
            s.set_status(status.into());
            s.set_status_kind(kind);
            s.set_progress(progress);
        }
        sleep(Duration::from_millis(wait_ms)).await;
    }
    if let Some(s) = splash.upgrade() {
        s.set_step(3);
        s.set_status("Ready!".into());
        s.set_status_kind(1);
        s.set_progress(100.0);
    }

    if let Some(remaining) = SPLASH_MIN.checked_sub(started.elapsed()) {
        sleep(remaining).await;
    }

    if let Some(ui) = ui.upgrade() {
        let _ = ui.show();
    }
    sleep(Duration::from_millis(150)).await;
    if let Some(s) = splash.upgrade() {
        let _ = s.hide();
    }
}

fn wire_callbacks(ui: &MainWindow, selection: &Rc<Selection>, dialogs: &Rc<dialogs::DialogHost>) {
    let weak = ui.as_weak();

    {
        let (weak, selection) = (weak.clone(), selection.clone());
        ui.on_card_toggled(move |category, card| {
            selection.toggle(category as usize, card as usize);
            update_selection_ui(&weak.unwrap(), &selection);
        });
    }
    {
        let (weak, selection) = (weak.clone(), selection.clone());
        ui.on_select_all(move || {
            selection.set_all(true);
            update_selection_ui(&weak.unwrap(), &selection);
        });
    }
    {
        let (weak, selection) = (weak.clone(), selection.clone());
        ui.on_clear_selection(move || {
            selection.set_all(false);
            update_selection_ui(&weak.unwrap(), &selection);
        });
    }
    {
        let (weak, selection, dialogs) = (weak.clone(), selection.clone(), dialogs.clone());
        ui.on_run(move || {
            let scripts = selection.selected();
            let (weak, dialogs) = (weak.clone(), dialogs.clone());
            spawn(async move { run_scripts(weak, dialogs, scripts).await });
        });
    }
    {
        let (weak, selection) = (weak.clone(), selection.clone());
        ui.on_revert(move || {
            let scripts = selection.selected();
            let (weak, selection) = (weak.clone(), selection.clone());
            spawn(async move {
                revert_scripts(weak.clone(), scripts).await;
                if let Some(ui) = weak.upgrade() {
                    update_selection_ui(&ui, &selection);
                }
            });
        });
    }
    {
        let weak = weak.clone();
        ui.on_restore_point(move || {
            let weak = weak.clone();
            spawn(async move { create_restore_point(weak).await });
        });
    }
    ui.on_open_link(|url| platform::open_external(&url));

    dialogs::wire(ui, dialogs);
}

fn spawn(future: impl std::future::Future<Output = ()> + 'static) {
    slint::spawn_local(future).expect("event loop is available");
}

async fn run_scripts(weak: slint::Weak<MainWindow>, dialogs: Rc<dialogs::DialogHost>, scripts: Vec<&'static Script>) {
    let (interactive, silent): (Vec<_>, Vec<_>) =
        scripts.into_iter().partition(|s| matches!(s.kind, Kind::Interactive(_)));

    for script in interactive {
        let Kind::Interactive(kind) = script.kind else { continue };
        let Some(result) = dialogs.run(kind).await else { continue };
        let Some(ui) = weak.upgrade() else { return };
        ui.set_status_message(if result.success {
            format!("{}: {}", script.name, result.message).into()
        } else {
            format!("{} failed: {}", script.name, result.message).into()
        });
    }

    if silent.is_empty() {
        return;
    }
    let Some(ui) = weak.upgrade() else { return };
    let dialog = ProgressDialog::open(&ui, "Running Scripts...");
    drop(ui);

    let (mut succeeded, mut failed) = (0, 0);
    for (i, script) in silent.iter().enumerate() {
        let Kind::Tweak { apply, .. } = script.kind else { continue };
        dialog.add_log(format!("Running: {}...", script.name), LineStyle::Running);
        let result = run_tweak(apply).await;
        if result.success {
            dialog.add_log(format!("  {} - completed", script.name), LineStyle::Ok);
            succeeded += 1;
        } else {
            dialog.add_log(format!("  {} - failed: {}", script.name, result.message), LineStyle::Error);
            failed += 1;
        }
        dialog.set_progress((i + 1) * 100 / silent.len());
    }

    finish_with_summary(&dialog, succeeded, failed, "script(s) completed successfully", "succeeded");
    if let Some(ui) = weak.upgrade() {
        ui.set_status_message(format!("Last run: {succeeded}/{} scripts OK", silent.len()).into());
    }
}

async fn revert_scripts(weak: slint::Weak<MainWindow>, scripts: Vec<&'static Script>) {
    let to_revert: Vec<_> = scripts.into_iter().filter_map(|s| s.revert().map(|r| (s, r))).collect();
    if to_revert.is_empty() {
        return;
    }
    let Some(ui) = weak.upgrade() else { return };
    let dialog = ProgressDialog::open(&ui, "Reverting Tweaks...");
    drop(ui);

    let (mut succeeded, mut failed) = (0, 0);
    for (i, (script, revert)) in to_revert.iter().enumerate() {
        dialog.add_log(format!("Reverting: {}...", script.name), LineStyle::Running);

        let timeout = sleep(Duration::from_secs(10)).fuse();
        let run = run_tweak(*revert).fuse();
        futures::pin_mut!(timeout, run);
        let result = futures::select! {
            result = run => result,
            () = timeout => ScriptResult::failed(
                "Timed out, tweak was probably applied/reverted but did not confirm it, this is a common issue and is being worked on.",
            ),
        };

        if result.success {
            dialog.add_log(format!("  {} - reverted", script.name), LineStyle::Ok);
            succeeded += 1;
        } else {
            dialog.add_log(format!("  {} - failed: {}", script.name, result.message), LineStyle::Error);
            failed += 1;
        }
        dialog.set_progress((i + 1) * 100 / to_revert.len());
    }

    finish_with_summary(&dialog, succeeded, failed, "tweak(s) reverted successfully", "reverted");
    if let Some(ui) = weak.upgrade() {
        ui.set_status_message(format!("Last revert: {succeeded}/{} scripts OK", to_revert.len()).into());
    }
}

fn finish_with_summary(dialog: &ProgressDialog, succeeded: usize, failed: usize, all_ok: &str, ok_word: &str) {
    if failed == 0 {
        dialog.add_log(format!("All {succeeded} {all_ok}."), LineStyle::Done);
    } else {
        dialog.add_log(format!("Done: {succeeded} {ok_word}, {failed} failed."), LineStyle::Error);
    }
    dialog.finish();
}

async fn create_restore_point(weak: slint::Weak<MainWindow>) {
    let Some(ui) = weak.upgrade() else { return };
    let dialog = ProgressDialog::open(&ui, "Creating Restore Point...");
    drop(ui);

    dialog.add_log("Creating restore point...", LineStyle::Running);
    let result = run_tweak(tweaks::restore_point::create).await;
    if result.success {
        dialog.add_log("Restore point created successfully.", LineStyle::Ok);
    } else {
        dialog.add_log(format!("Failed: {}", result.message), LineStyle::Error);
    }
    dialog.set_progress(100);
    dialog.finish();
}

async fn check_for_updates(ui: &MainWindow, dialogs: &dialogs::DialogHost) {
    let Ok(Some(update)) = runner::on_worker(update::check).await else { return };
    let update = std::sync::Arc::new(update);

    let title = format!("KASPAR v{} is available.", update.TargetFullRelease.Version);
    let body = "A new version was detected. Do you want to download and install it now?";
    if !dialogs.message(&title, body, "Download and Install", "Later").await {
        return;
    }

    // Progress-only dialog while downloading; it can't be dismissed.
    ui.set_message_title("Downloading Update...".into());
    ui.set_message_body("".into());
    ui.set_message_progress(0.0);
    ui.set_dialog("message".into());

    let weak = ui.as_weak();
    let to_download = update.clone();
    let downloaded = runner::on_worker(move || {
        update::download(&to_download, move |percent| {
            let weak = weak.clone();
            let _ = slint::invoke_from_event_loop(move || {
                if let Some(ui) = weak.upgrade() {
                    ui.set_message_progress(f32::from(percent));
                }
            });
        })
    })
    .await
    .and_then(|r| r);
    ui.set_message_progress(-1.0);
    ui.set_dialog("".into());

    if let Err(message) = downloaded {
        ui.set_status_message(format!("Update failed: {message}").into());
        return;
    }

    dialogs.message("Update downloaded.", "KASPAR will restart and install the update now.", "Restart Now", "").await;
    if let Err(message) = update::apply_and_restart(&update) {
        ui.set_status_message(format!("Update failed: {message}").into());
    }
}
