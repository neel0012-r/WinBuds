use std::path::{Path, PathBuf};
use winreg::enums::HKEY_CURRENT_USER;
use winreg::RegKey;

pub const DEFAULT_REPO: &str = "neel0012-r/WinBuds";

#[derive(Debug, Clone)]
pub struct SetupOptions {
    pub repo: String,
    pub install_dir: PathBuf,
    pub local_zip: Option<PathBuf>,
    pub verify_package: Option<PathBuf>,
    pub auto_update: bool,
    pub uninstall: bool,
    pub silent: bool,
    pub is_temp_copy: bool,
}

impl SetupOptions {
    pub fn parse<I, S>(args: I) -> Self
    where
        I: IntoIterator<Item = S>,
        S: AsRef<str>,
    {
        let items: Vec<String> = args.into_iter().map(|s| s.as_ref().to_string()).collect();
        let mut auto_update = false;
        let mut uninstall = false;
        let mut silent = false;
        let mut is_temp_copy = false;
        let mut repo = DEFAULT_REPO.to_string();
        let mut local_zip: Option<PathBuf> = None;
        let mut verify_package: Option<PathBuf> = None;
        let mut install_dir_override: Option<PathBuf> = None;

        let mut i = 0;
        while i < items.len() {
            let a = &items[i];
            if a.eq_ignore_ascii_case("--update") || a.eq_ignore_ascii_case("/update") {
                auto_update = true;
            } else if a.eq_ignore_ascii_case("--uninstall") || a.eq_ignore_ascii_case("/uninstall") {
                uninstall = true;
            } else if a.eq_ignore_ascii_case("--silent") || a.eq_ignore_ascii_case("/S") {
                silent = true;
            } else if a.eq_ignore_ascii_case("--elevated-temp") {
                is_temp_copy = true;
            } else if a.eq_ignore_ascii_case("--repo") && i + 1 < items.len() {
                i += 1;
                repo = items[i].clone();
            } else if a.eq_ignore_ascii_case("--local-zip") && i + 1 < items.len() {
                i += 1;
                local_zip = Some(PathBuf::from(&items[i]));
            } else if a.eq_ignore_ascii_case("--install-dir") && i + 1 < items.len() {
                i += 1;
                install_dir_override = Some(PathBuf::from(&items[i]));
            } else if a.eq_ignore_ascii_case("--verify-package") && i + 1 < items.len() {
                i += 1;
                verify_package = Some(PathBuf::from(&items[i]));
            }
            i += 1;
        }

        let install_dir = match install_dir_override {
            Some(dir) => absolute_path(&dir),
            None => resolve_install_dir(auto_update || uninstall),
        };

        Self {
            repo,
            install_dir,
            local_zip,
            verify_package,
            auto_update,
            uninstall,
            silent,
            is_temp_copy,
        }
    }
}

pub fn default_install_dir() -> PathBuf {
    let local_app_data = std::env::var_os("LOCALAPPDATA")
        .map(PathBuf::from)
        .unwrap_or_else(|| PathBuf::from(r"C:\Users\Default\AppData\Local"));
    local_app_data.join("Programs").join("WinBuds")
}

pub fn resolve_install_dir(prefer_registry: bool) -> PathBuf {
    if prefer_registry {
        let hkcu = RegKey::predef(HKEY_CURRENT_USER);
        if let Ok(key) = hkcu.open_subkey(r"Software\Microsoft\Windows\CurrentVersion\Uninstall\WinBuds") {
            if let Ok(loc) = key.get_value::<String, _>("InstallLocation") {
                let trimmed = loc.trim();
                if !trimmed.is_empty() {
                    return PathBuf::from(trimmed);
                }
            }
        }
    }
    default_install_dir()
}

fn absolute_path(p: &Path) -> PathBuf {
    if p.is_absolute() {
        p.to_path_buf()
    } else {
        std::env::current_dir().map(|c| c.join(p)).unwrap_or_else(|_| p.to_path_buf())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_cli_flags_cleanly() {
        let opts = SetupOptions::parse([
            "--update",
            "--repo",
            "custom/WinBuds",
            "--install-dir",
            r"C:\Temp\WB",
            "--silent",
        ]);
        assert!(opts.auto_update);
        assert!(opts.silent);
        assert!(!opts.uninstall);
        assert_eq!(opts.repo, "custom/WinBuds");
        assert_eq!(opts.install_dir, PathBuf::from(r"C:\Temp\WB"));
    }
}
