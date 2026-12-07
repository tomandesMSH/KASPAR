//! Bridges blocking work and the Slint event loop: run on a worker thread, `.await` the result on the UI thread.

use std::time::Duration;

use futures::channel::oneshot;

/// The outcome of a tweak, as shown in the log and status bar.
#[derive(Debug, Clone)]
pub struct ScriptResult {
    pub success: bool,
    pub message: String,
}

impl ScriptResult {
    pub fn ok(message: impl Into<String>) -> Self {
        Self { success: true, message: message.into() }
    }

    pub fn failed(message: impl Into<String>) -> Self {
        Self { success: false, message: message.into() }
    }

    pub fn from_result(result: Result<(), String>, success_message: impl Into<String>) -> Self {
        match result {
            Ok(()) => Self::ok(success_message),
            Err(message) => Self::failed(message),
        }
    }
}

/// Runs `work` on a new thread. A panic becomes an `Err` with its message instead of taking the app down.
pub async fn on_worker<T: Send + 'static>(work: impl FnOnce() -> T + Send + 'static) -> Result<T, String> {
    let (tx, rx) = oneshot::channel();
    std::thread::spawn(move || {
        let outcome = std::panic::catch_unwind(std::panic::AssertUnwindSafe(work)).map_err(|panic| {
            panic
                .downcast_ref::<&str>()
                .map(|s| s.to_string())
                .or_else(|| panic.downcast_ref::<String>().cloned())
                .unwrap_or_else(|| "The tweak crashed unexpectedly.".to_owned())
        });
        let _ = tx.send(outcome);
    });
    rx.await.unwrap_or_else(|_| Err("The tweak stopped unexpectedly.".to_owned()))
}

/// Runs an in-process tweak on a worker thread and reports the outcome.
pub async fn run_tweak(tweak: fn() -> Result<(), String>) -> ScriptResult {
    let result = on_worker(tweak).await.and_then(|r| r);
    ScriptResult::from_result(result, "Completed.")
}

/// Waits without blocking the event loop. Must be awaited on the UI thread.
pub async fn sleep(duration: Duration) {
    let (tx, rx) = oneshot::channel::<()>();
    slint::Timer::single_shot(duration, move || {
        let _ = tx.send(());
    });
    let _ = rx.await;
}
