fn main() {
    if cfg!(target_os = "windows") {
        let mut res = winres::WindowsResource::new();
        res.set_icon("../assets/WinBuds.ico");
        res.set("ProductName", "WinBuds Setup");
        res.set("FileDescription", "WinBuds Online Installer");
        res.set("LegalCopyright", "GPL-3.0-or-later");
        if let Err(e) = res.compile() {
            eprintln!("winres failed: {e}");
            std::process::exit(1);
        }
    }
}
