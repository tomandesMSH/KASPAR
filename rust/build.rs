fn main() {
    // Dark Fluent widgets, matching the WinUI app's RequestedTheme="Dark".
    let config = slint_build::CompilerConfiguration::new().with_style("fluent-dark".into());
    slint_build::compile_with_config("ui/app.slint", config).expect("failed to compile the Slint UI");

    // App icon + manifest (PerMonitorV2 DPI awareness, Windows 10 compatibility) go into the .exe.
    if std::env::var("CARGO_CFG_TARGET_OS").as_deref() == Ok("windows") {
        embed_resource::compile("assets/kaspar.rc", embed_resource::NONE)
            .manifest_required()
            .expect("failed to embed Windows resources");
    }
}
