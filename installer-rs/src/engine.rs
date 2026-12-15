use crate::cli::SetupOptions;
use serde::Deserialize;
use sha2::{Digest, Sha256};
use std::collections::HashMap;
use std::ffi::OsStr;
use std::fs::{self, File};
use std::io::{self, Read, Write};
use std::os::windows::ffi::OsStrExt;
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::ptr;
use std::thread;
use std::time::{Duration, Instant};
use winreg::enums::{HKEY_CURRENT_USER, KEY_READ, KEY_WRITE};
use winreg::RegKey;
use windows_sys::Win32::Foundation::{
    CloseHandle, GENERIC_READ, GENERIC_WRITE, HANDLE, INVALID_HANDLE_VALUE,
};
use windows_sys::Win32::Security::Authorization::ConvertSidToStringSidW;
use windows_sys::Win32::Security::{GetTokenInformation, TokenUser, TOKEN_QUERY, TOKEN_USER};
use windows_sys::Win32::Storage::FileSystem::{CreateFileW, WriteFile, OPEN_EXISTING};
use windows_sys::Win32::System::Memory::LocalFree;
use windows_sys::Win32::System::Threading::{GetCurrentProcess, OpenProcessToken};
use zip::ZipArchive;

const FULL_ZIP_NAME: &str = "WinBuds-win-x64.zip";
const PATCH_ZIP_NAME: &str = "WinBuds-app.zip";
const RUNTIME_STAMP: &str = "net10.0-wasdk2.3.1";
const TASK_NAME: &str = r"\WinBuds\WinBudsWorker";
const APP_VERSION: &str = "1.0.0";
const CREATE_NO_WINDOW: u32 = 0x0800_0000;

#[derive(Deserialize)]
struct GitHubRelease {
    #[serde(default)]
    assets: Vec<GitHubAsset>,
}

#[derive(Deserialize)]
struct GitHubAsset {
    name: String,
    browser_download_url: String,
}

struct ReleasePackage {
    asset_name: String,
    download_url: String,
    sha256: Option<String>,
}

pub fn validate_package_target(zip_path: &Path, install_dir: &Path) -> bool {
    if !zip_path.is_file() {
        return false;
    }
    let is_delta = !zip_contains_file(zip_path, "coreclr.dll");
    !is_delta || install_dir.join("coreclr.dll").is_file()
}

pub fn zip_contains_file(zip_path: &Path, target_name: &str) -> bool {
    let Ok(file) = File::open(zip_path) else {
        return false;
    };
    let Ok(mut arc) = ZipArchive::new(file) else {
        return false;
    };
    for i in 0..arc.len() {
        if let Ok(entry) = arc.by_index(i) {
            if let Some(name) = Path::new(entry.name()).file_name().and_then(|n| n.to_str()) {
                if name.eq_ignore_ascii_case(target_name) {
                    return true;
                }
            }
        }
    }
    false
}

pub fn maybe_relaunch_from_temp(opts: &SetupOptions, raw_args: &[String]) -> Result<bool, String> {
    if !(opts.auto_update || opts.uninstall) || opts.is_temp_copy {
        return Ok(false);
    }
    let current_exe = std::env::current_exe().map_err(|e| e.to_string())?;
    if !paths_start_with(&current_exe, &opts.install_dir) {
        return Ok(false);
    }

    let temp_exe = std::env::temp_dir().join(format!("WinBudsSetup-{}.exe", std::process::id()));
    fs::copy(&current_exe, &temp_exe).map_err(|e| e.to_string())?;

    let mut cmd = Command::new(&temp_exe);
    for a in raw_args {
        cmd.arg(a);
    }
    cmd.arg("--elevated-temp");
    cmd.spawn().map_err(|e| e.to_string())?;
    Ok(true)
}

pub fn run_install<F>(
    opts: &SetupOptions,
    create_desktop: bool,
    enable_startup: bool,
    mut on_progress: F,
) -> Result<(), String>
where
    F: FnMut(f64, &str),
{
    let mut temp_download: Option<PathBuf> = None;

    let result = (|| -> Result<(), String> {
        let (zip_to_extract, expected_sha) = if let Some(local) = &opts.local_zip {
            if !local.is_file() {
                return Err(format!("Local package not found: {}", local.display()));
            }
            on_progress(15.0, "Verifying local package...");
            let sha_sidecar = PathBuf::from(format!("{}.sha256", local.display()));
            let sha = if sha_sidecar.is_file() {
                fs::read_to_string(&sha_sidecar)
                    .ok()
                    .and_then(|s| parse_sha256_line(&s))
            } else {
                None
            };
            (local.clone(), sha)
        } else {
            on_progress(6.0, &format!("Checking latest GitHub Release ({})...", opts.repo));
            let can_delta = has_matching_runtime_stamp(&opts.install_dir);
            let pkg = fetch_release(&opts.repo, can_delta)?;
            let dl_path = std::env::temp_dir().join(format!("WinBuds-{}-{}", std::process::id(), pkg.asset_name));
            temp_download = Some(dl_path.clone());
            download_with_progress(&pkg.download_url, &dl_path, &pkg.asset_name, &mut on_progress)?;
            (dl_path, pkg.sha256)
        };

        if !validate_package_target(&zip_to_extract, &opts.install_dir) {
            return Err("Delta patch cannot be applied to an empty installation directory. Please use the full package.".into());
        }

        if let Some(expected) = expected_sha {
            on_progress(78.0, "Verifying SHA-256 integrity...");
            let actual = compute_sha256(&zip_to_extract)?;
            if !actual.eq_ignore_ascii_case(&expected) {
                return Err("SHA-256 checksum verification failed for downloaded package.".into());
            }
        }

        on_progress(84.0, "Closing running WinBuds processes...");
        stop_running_processes_gracefully();

        on_progress(90.0, "Extracting WinBuds application files...");
        extract_zip_safe(&zip_to_extract, &opts.install_dir)?;

        on_progress(95.0, "Configuring Windows shortcuts & startup...");
        register_shortcuts_and_startup(opts, create_desktop, enable_startup)?;

        on_progress(100.0, "WinBuds is installed and ready!");
        Ok(())
    })();

    if let Some(tmp) = temp_download {
        let _ = fs::remove_file(tmp);
    }

    result
}

pub fn run_uninstall<F>(opts: &SetupOptions, mut on_progress: F) -> Result<(), String>
where
    F: FnMut(f64, &str),
{
    on_progress(18.0, "Stopping running WinBuds processes...");
    stop_running_processes_gracefully();

    on_progress(44.0, "Removing Windows startup task...");
    run_hidden("schtasks.exe", &["/Delete", "/TN", TASK_NAME, "/F"]);

    on_progress(68.0, "Removing shortcuts & uninstall entry...");
    if let Some(desktop) = special_folder_desktop() {
        let _ = fs::remove_file(desktop.join("WinBuds.lnk"));
    }
    if let Some(programs) = special_folder_programs() {
        let _ = fs::remove_file(programs.join("WinBuds.lnk"));
    }
    let hkcu = RegKey::predef(HKEY_CURRENT_USER);
    let _ = hkcu.delete_subkey_all(r"Software\Microsoft\Windows\CurrentVersion\Uninstall\WinBuds");

    on_progress(88.0, "Removing installed application files...");
    thread::sleep(Duration::from_millis(200));
    if opts.install_dir.exists() {
        let _ = fs::remove_dir_all(&opts.install_dir);
    }

    on_progress(100.0, "WinBuds has been removed from this PC.");
    Ok(())
}

pub fn launch_installed_app(install_dir: &Path) {
    let worker = install_dir.join("WinBuds.Worker.exe");
    if worker.is_file() {
        let _ = Command::new(&worker).spawn();
    }
    let ui = install_dir.join("WinBuds.UI.exe");
    if ui.is_file() {
        let _ = Command::new(&ui).spawn();
    }
}

fn has_matching_runtime_stamp(install_dir: &Path) -> bool {
    let stamp = install_dir.join(".runtime-id");
    let coreclr = install_dir.join("coreclr.dll");
    if !stamp.is_file() || !coreclr.is_file() {
        return false;
    }
    fs::read_to_string(stamp)
        .map(|s| s.trim().eq_ignore_ascii_case(RUNTIME_STAMP))
        .unwrap_or(false)
}

fn fetch_release(repo: &str, prefer_delta: bool) -> Result<ReleasePackage, String> {
    let url = format!("https://api.github.com/repos/{repo}/releases/latest");
    let resp = ureq::get(&url)
        .set("User-Agent", "WinBudsSetup/1.0")
        .set("Accept", "application/vnd.github+json")
        .call()
        .map_err(|e| format!("GitHub release lookup failed: {e}"))?;

    let rel: GitHubRelease = resp
        .into_json()
        .map_err(|e| format!("Invalid GitHub release JSON: {e}"))?;

    let mut map = HashMap::<String, String>::new();
    for asset in rel.assets {
        map.insert(asset.name.to_lowercase(), asset.browser_download_url);
    }

    let (chosen_name, chosen_url) = if prefer_delta && map.contains_key(&PATCH_ZIP_NAME.to_lowercase()) {
        (PATCH_ZIP_NAME.to_string(), map[&PATCH_ZIP_NAME.to_lowercase()].clone())
    } else if let Some(u) = map.get(&FULL_ZIP_NAME.to_lowercase()) {
        (FULL_ZIP_NAME.to_string(), u.clone())
    } else if let Some((k, u)) = map.iter().find(|(k, _)| k.ends_with(".zip")) {
        (k.clone(), u.clone())
    } else {
        return Err(format!("No WinBuds release archive found in {repo}."));
    };

    let sha_key = format!("{}.sha256", chosen_name.to_lowercase());
    let sha256 = map.get(&sha_key).and_then(|sha_url| {
        ureq::get(sha_url)
            .set("User-Agent", "WinBudsSetup/1.0")
            .call()
            .ok()
            .and_then(|r| r.into_string().ok())
            .and_then(|txt| parse_sha256_line(&txt))
    });

    Ok(ReleasePackage {
        asset_name: chosen_name,
        download_url: chosen_url,
        sha256,
    })
}

fn download_with_progress<F>(
    url: &str,
    dest_path: &Path,
    label: &str,
    on_progress: &mut F,
) -> Result<(), String>
where
    F: FnMut(f64, &str),
{
    let resp = ureq::get(url)
        .set("User-Agent", "WinBudsSetup/1.0")
        .call()
        .map_err(|e| format!("Download failed: {e}"))?;

    let total = resp
        .header("Content-Length")
        .and_then(|s| s.parse::<u64>().ok())
        .unwrap_or(0);

    let mut reader = resp.into_reader();
    let mut dst = File::create(dest_path).map_err(|e| format!("Cannot write temp zip: {e}"))?;
    let mut buf = [0u8; 65536];
    let mut downloaded: u64 = 0;
    let mut last_ui = Instant::now();

    loop {
        let n = reader.read(&mut buf).map_err(|e| format!("Download read error: {e}"))?;
        if n == 0 {
            break;
        }
        dst.write_all(&buf[..n]).map_err(|e| format!("Disk write error: {e}"))?;
        downloaded += n as u64;

        if last_ui.elapsed() >= Duration::from_millis(75) {
            last_ui = Instant::now();
            if total > 0 {
                let pct = 10.0 + (64.0 * downloaded as f64 / total as f64);
                on_progress(
                    pct,
                    &format!(
                        "Downloading {} ({:.1} / {:.1} MB)...",
                        label,
                        downloaded as f64 / 1_048_576.0,
                        total as f64 / 1_048_576.0
                    ),
                );
            } else {
                on_progress(
                    35.0,
                    &format!("Downloading {} ({:.1} MB)...", label, downloaded as f64 / 1_048_576.0),
                );
            }
        }
    }

    on_progress(75.0, &format!("Downloaded {label}."));
    Ok(())
}

fn parse_sha256_line(txt: &str) -> Option<String> {
    txt.split_whitespace().next().map(|s| s.to_string())
}

fn compute_sha256(path: &Path) -> Result<String, String> {
    let mut file = File::open(path).map_err(|e| e.to_string())?;
    let mut hasher = Sha256::new();
    let mut buf = [0u8; 65536];
    loop {
        let n = file.read(&mut buf).map_err(|e| e.to_string())?;
        if n == 0 {
            break;
        }
        hasher.update(&buf[..n]);
    }
    let digest = hasher.finalize();
    Ok(digest.iter().map(|b| format!("{b:02x}")).collect())
}

fn extract_zip_safe(zip_path: &Path, install_dir: &Path) -> Result<(), String> {
    fs::create_dir_all(install_dir).map_err(|e| format!("Failed to create install folder: {e}"))?;
    let file = File::open(zip_path).map_err(|e| format!("Failed to open archive: {e}"))?;
    let mut arc = ZipArchive::new(file).map_err(|e| format!("Corrupt zip archive: {e}"))?;

    for i in 0..arc.len() {
        let mut entry = arc.by_index(i).map_err(|e| e.to_string())?;
        let Some(rel) = entry.enclosed_name().map(|p| p.to_path_buf()) else {
            continue;
        };
        if entry.is_dir() {
            fs::create_dir_all(install_dir.join(&rel)).map_err(|e| e.to_string())?;
            continue;
        }
        let dest = install_dir.join(&rel);
        if let Some(parent) = dest.parent() {
            fs::create_dir_all(parent).map_err(|e| e.to_string())?;
        }
        let mut out = File::create(&dest).map_err(|e| format!("Cannot overwrite {}: {e}", dest.display()))?;
        io::copy(&mut entry, &mut out).map_err(|e| e.to_string())?;
    }
    Ok(())
}

fn register_shortcuts_and_startup(opts: &SetupOptions, create_desktop: bool, enable_startup: bool) -> Result<(), String> {
    let install_dir = &opts.install_dir;
    let worker_exe = install_dir.join("WinBuds.Worker.exe");
    let ui_exe = install_dir.join("WinBuds.UI.exe");
    let dest_setup = install_dir.join("WinBudsSetup.exe");
    let ico_path = install_dir.join("app.ico");

    if let Ok(self_exe) = std::env::current_exe() {
        if !self_exe.eq(&dest_setup) {
            let _ = fs::copy(&self_exe, &dest_setup);
        }
    }

    if let Some(programs) = special_folder_programs() {
        create_shortcut(&programs.join("WinBuds.lnk"), &ui_exe, install_dir, &ico_path);
    }

    if let Some(desktop) = special_folder_desktop() {
        let desktop_lnk = desktop.join("WinBuds.lnk");
        if opts.auto_update {
            if desktop_lnk.is_file() {
                create_shortcut(&desktop_lnk, &ui_exe, install_dir, &ico_path);
            }
        } else if create_desktop {
            create_shortcut(&desktop_lnk, &ui_exe, install_dir, &ico_path);
        }
    }

    if worker_exe.is_file() {
        let should_task = if opts.auto_update {
            is_scheduled_task_present()
        } else {
            enable_startup
        };
        if should_task {
            let tr = format!("\"{}\"", worker_exe.display());
            run_hidden(
                "schtasks.exe",
                &["/Create", "/TN", TASK_NAME, "/TR", &tr, "/SC", "ONLOGON", "/RL", "LIMITED", "/F"],
            );
        }
    }

    let hkcu = RegKey::predef(HKEY_CURRENT_USER);
    let (key, _) = hkcu
        .create_subkey_with_flags(
            r"Software\Microsoft\Windows\CurrentVersion\Uninstall\WinBuds",
            KEY_READ | KEY_WRITE,
        )
        .map_err(|e| format!("Failed writing Uninstall registry key: {e}"))?;

    let _ = key.set_value("DisplayName", &"WinBuds");
    let _ = key.set_value("DisplayVersion", &APP_VERSION);
    let _ = key.set_value("Publisher", &"WinBuds Contributors (GPL-3.0-or-later)");
    let _ = key.set_value("InstallLocation", &install_dir.to_string_lossy().as_ref());
    let _ = key.set_value("DisplayIcon", &ico_path.to_string_lossy().as_ref());
    let _ = key.set_value("UninstallString", &format!("\"{}\" --uninstall", dest_setup.display()));
    let _ = key.set_value("NoModify", &1u32);
    let _ = key.set_value("NoRepair", &1u32);

    Ok(())
}

pub fn stop_running_processes_gracefully() {
    send_worker_quit_ipc();

    // Wait up to 1.5s for graceful NIM_DELETE + exit, then session-scoped stop for WinBuds UI/Worker
    let start = Instant::now();
    while start.elapsed() < Duration::from_millis(1400) {
        if !any_winbuds_process_running() {
            return;
        }
        thread::sleep(Duration::from_millis(120));
    }

    let ps_cmd = "$s=(Get-Process -Id $PID).SessionId; Get-Process -Name 'WinBuds.UI','WinBuds.Worker' -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $s } | Stop-Process -Force -ErrorAction SilentlyContinue";
    run_hidden("powershell.exe", &["-NoProfile", "-NonInteractive", "-Command", ps_cmd]);
}

fn any_winbuds_process_running() -> bool {
    for name in ["WinBuds.Worker.exe", "WinBuds.UI.exe"] {
        let filter = format!("IMAGENAME eq {name}");
        if let Ok(out) = Command::new("tasklist.exe")
            .args(["/NH", "/FI", &filter])
            .creation_flags(CREATE_NO_WINDOW)
            .output()
        {
            let text = String::from_utf8_lossy(&out.stdout);
            if text.to_ascii_lowercase().contains(&name.to_ascii_lowercase()) {
                return true;
            }
        }
    }
    false
}

fn send_worker_quit_ipc() {
    let Some(sid) = current_user_safe_sid() else {
        return;
    };
    let pipe_path = format!(r"\\.\pipe\WinBuds.Worker.Pipe.{sid}");
    let wide = to_wide(&pipe_path);
    unsafe {
        let handle = CreateFileW(
            wide.as_ptr(),
            GENERIC_READ | GENERIC_WRITE,
            0,
            ptr::null(),
            OPEN_EXISTING,
            0,
            ptr::null_mut(),
        );
        if handle == INVALID_HANDLE_VALUE {
            return;
        }
        let payload = br#"{"action":"quit"}"#;
        let len_le = (payload.len() as u32).to_le_bytes();
        let mut frame = Vec::with_capacity(4 + payload.len());
        frame.extend_from_slice(&len_le);
        frame.extend_from_slice(payload);

        let mut written: u32 = 0;
        let _ = WriteFile(
            handle,
            frame.as_ptr() as *const _,
            frame.len() as u32,
            &mut written,
            ptr::null_mut(),
        );
        let _ = CloseHandle(handle);
    }
}

fn current_user_safe_sid() -> Option<String> {
    unsafe {
        let mut h_token: HANDLE = ptr::null_mut();
        if OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut h_token) == 0 {
            return None;
        }
        let mut needed: u32 = 0;
        GetTokenInformation(h_token, TokenUser, ptr::null_mut(), 0, &mut needed);
        if needed == 0 {
            CloseHandle(h_token);
            return None;
        }
        let mut buf = vec![0u8; needed as usize];
        if GetTokenInformation(h_token, TokenUser, buf.as_mut_ptr() as *mut _, needed, &mut needed) == 0 {
            CloseHandle(h_token);
            return None;
        }
        CloseHandle(h_token);

        let token_user = buf.as_ptr() as *const TOKEN_USER;
        let sid_ptr = (*token_user).User.Sid;
        let mut wide_sid: *mut u16 = ptr::null_mut();
        if ConvertSidToStringSidW(sid_ptr, &mut wide_sid) == 0 || wide_sid.is_null() {
            return None;
        }
        let len = (0..).take_while(|&i| *wide_sid.add(i) != 0).count();
        let raw = String::from_utf16_lossy(std::slice::from_raw_parts(wide_sid, len));
        LocalFree(wide_sid as *mut _);

        let safe: String = raw
            .chars()
            .map(|c| if c.is_ascii_alphanumeric() || c == '-' { c } else { '_' })
            .collect();
        Some(safe)
    }
}

fn is_scheduled_task_present() -> bool {
    Command::new("schtasks.exe")
        .args(["/Query", "/TN", TASK_NAME])
        .creation_flags(CREATE_NO_WINDOW)
        .status()
        .map(|s| s.success())
        .unwrap_or(false)
}

fn run_hidden(exe: &str, args: &[&str]) {
    let _ = Command::new(exe)
        .args(args)
        .creation_flags(CREATE_NO_WINDOW)
        .status();
}

fn create_shortcut(lnk: &Path, target: &Path, work_dir: &Path, icon: &Path) {
    let escape_ps = |p: &Path| p.to_string_lossy().replace('\'', "''");
    let script = format!(
        "$ws = New-Object -ComObject WScript.Shell; $s = $ws.CreateShortcut('{}'); $s.TargetPath = '{}'; $s.WorkingDirectory = '{}'; if (Test-Path '{}') {{ $s.IconLocation = '{}' }}; $s.Save()",
        escape_ps(lnk),
        escape_ps(target),
        escape_ps(work_dir),
        escape_ps(icon),
        escape_ps(icon)
    );
    run_hidden("powershell.exe", &["-NoProfile", "-NonInteractive", "-Command", &script]);
}

fn special_folder_desktop() -> Option<PathBuf> {
    std::env::var_os("USERPROFILE").map(|u| PathBuf::from(u).join("Desktop"))
}

fn special_folder_programs() -> Option<PathBuf> {
    std::env::var_os("APPDATA").map(|a| {
        PathBuf::from(a)
            .join("Microsoft")
            .join("Windows")
            .join("Start Menu")
            .join("Programs")
    })
}

fn paths_start_with(path: &Path, base: &Path) -> bool {
    let p = path.to_string_lossy().to_ascii_lowercase();
    let b = base.to_string_lossy().to_ascii_lowercase();
    p.starts_with(&b)
}

fn to_wide(s: &str) -> Vec<u16> {
    OsStr::new(s).encode_wide().chain(std::iter::once(0)).collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn sha256_parser_extracts_hex() {
        assert_eq!(
            parse_sha256_line("abcdef0123456789  WinBuds-app.zip\n"),
            Some("abcdef0123456789".to_string())
        );
    }

    #[test]
    fn delta_guard_rejects_empty_dir_and_accepts_coreclr_dir() {
        let dir = std::env::temp_dir().join(format!("winbuds-rs-test-{}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);
        fs::create_dir_all(&dir).unwrap();

        let zip_path = dir.join("delta.zip");
        {
            let f = File::create(&zip_path).unwrap();
            let mut w = zip::ZipWriter::new(f);
            let opts = zip::write::SimpleFileOptions::default();
            w.start_file("WinBuds.UI.dll", opts).unwrap();
            w.write_all(b"dummy").unwrap();
            w.finish().unwrap();
        }

        let target = dir.join("install");
        fs::create_dir_all(&target).unwrap();
        assert!(!validate_package_target(&zip_path, &target));

        File::create(target.join("coreclr.dll")).unwrap();
        assert!(validate_package_target(&zip_path, &target));

        let _ = fs::remove_dir_all(&dir);
    }
}
