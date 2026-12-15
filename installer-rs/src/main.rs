#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod cli;
mod engine;

use cli::SetupOptions;
use serde::Deserialize;
use std::sync::{Arc, Mutex};
use std::thread;
use tao::dpi::{LogicalSize, PhysicalPosition};
use tao::event::{Event, WindowEvent};
use tao::event_loop::{ControlFlow, EventLoopBuilder, EventLoopProxy};
use tao::platform::windows::WindowExtWindows;
use tao::window::WindowBuilder;
use windows_sys::Win32::Foundation::HWND;
use windows_sys::Win32::Graphics::Dwm::{
    DwmExtendFrameIntoClientArea, DwmSetWindowAttribute, DWMSBT_TABBEDWINDOW,
    DWMWA_SYSTEMBACKDROP_TYPE, DWMWA_USE_IMMERSIVE_DARK_MODE, DWMWA_WINDOW_CORNER_PREFERENCE,
    DWMWCP_ROUND,
};
use windows_sys::Win32::UI::Controls::MARGINS;
use wry::WebViewBuilder;

const LOGO_PNG: &[u8] = include_bytes!("../../assets/icon-192.png");
const UI_TEMPLATE: &str = include_str!("ui.html");

#[derive(Debug, Clone)]
enum UserEvent {
    StartAction { desktop: bool, startup: bool },
    Progress(f64, String),
    Done(bool),
    Error(String),
    Drag,
    Minimize,
    LaunchAndExit,
    Quit,
}

#[derive(Deserialize)]
struct StartPayload {
    desktop: bool,
    startup: bool,
}

fn main() {
    let raw_args: Vec<String> = std::env::args().skip(1).collect();
    let opts = SetupOptions::parse(&raw_args);

    if let Some(pkg) = &opts.verify_package {
        let code = if engine::validate_package_target(pkg, &opts.install_dir) {
            0
        } else {
            2
        };
        std::process::exit(code);
    }

    if let Ok(true) = engine::maybe_relaunch_from_temp(&opts, &raw_args) {
        return;
    }

    let event_loop = EventLoopBuilder::<UserEvent>::with_user_event().build();
    let proxy = event_loop.create_proxy();

    let window = WindowBuilder::new()
        .with_title("WinBuds Setup")
        .with_inner_size(LogicalSize::new(560.0, 438.0))
        .with_resizable(false)
        .with_decorations(false)
        .with_transparent(true)
        .build(&event_loop)
        .expect("Failed to create WinBuds Setup window");

    center_window(&window);
    apply_windows11_mica(window.hwnd() as HWND);

    let logo_uri = format!("data:image/png;base64,{}", encode_base64(LOGO_PNG));
    let mode_json = serde_json::json!({
        "autoUpdate": opts.auto_update,
        "uninstall": opts.uninstall,
        "silent": opts.silent,
    })
    .to_string();

    let html = UI_TEMPLATE
        .replace("{{LOGO_DATA_URI}}", &logo_uri)
        .replace("{{INSTALL_DIR}}", &html_escape(&opts.install_dir.to_string_lossy()))
        .replace("{{INITIAL_MODE_JSON}}", &mode_json);

    let busy = Arc::new(Mutex::new(false));
    let ipc_proxy = proxy.clone();
    let webview = WebViewBuilder::new()
        .with_transparent(true)
        .with_devtools(false)
        .with_html(html)
        .with_ipc_handler(move |req| {
            let body = req.body().trim();
            match body {
                "drag" => {
                    let _ = ipc_proxy.send_event(UserEvent::Drag);
                }
                "minimize" => {
                    let _ = ipc_proxy.send_event(UserEvent::Minimize);
                }
                "close" | "cancel" => {
                    let _ = ipc_proxy.send_event(UserEvent::Quit);
                }
                "launch" => {
                    let _ = ipc_proxy.send_event(UserEvent::LaunchAndExit);
                }
                json_msg => {
                    if let Ok(parsed) = serde_json::from_str::<StartPayload>(json_msg) {
                        let _ = ipc_proxy.send_event(UserEvent::StartAction {
                            desktop: parsed.desktop,
                            startup: parsed.startup,
                        });
                    }
                }
            }
        })
        .build(&window)
        .expect("Failed to initialize WebView2");

    if opts.auto_update || opts.silent {
        let _ = proxy.send_event(UserEvent::StartAction {
            desktop: true,
            startup: true,
        });
    }

    event_loop.run(move |event, _, control_flow| {
        *control_flow = ControlFlow::Wait;

        match event {
            Event::WindowEvent {
                event: WindowEvent::CloseRequested,
                ..
            } => {
                *control_flow = ControlFlow::Exit;
            }
            Event::UserEvent(ev) => match ev {
                UserEvent::Drag => {
                    let _ = window.drag_window();
                }
                UserEvent::Minimize => {
                    window.set_minimized(true);
                }
                UserEvent::Quit => {
                    if !*busy.lock().unwrap() {
                        *control_flow = ControlFlow::Exit;
                    }
                }
                UserEvent::LaunchAndExit => {
                    engine::launch_installed_app(&opts.install_dir);
                    *control_flow = ControlFlow::Exit;
                }
                UserEvent::StartAction { desktop, startup } => {
                    let mut guard = busy.lock().unwrap();
                    if *guard {
                        return;
                    }
                    *guard = true;
                    drop(guard);
                    spawn_worker(opts.clone(), desktop, startup, proxy.clone());
                }
                UserEvent::Progress(pct, msg) => {
                    let js = format!(
                        "window.winbudsUpdate({}, {});",
                        pct,
                        serde_json::to_string(&msg).unwrap_or_else(|_| "\"\"".into())
                    );
                    let _ = webview.evaluate_script(&js);
                }
                UserEvent::Done(is_uninstall) => {
                    *busy.lock().unwrap() = false;
                    if (opts.auto_update || opts.silent) && !is_uninstall {
                        engine::launch_installed_app(&opts.install_dir);
                        *control_flow = ControlFlow::Exit;
                    } else if opts.silent && is_uninstall {
                        *control_flow = ControlFlow::Exit;
                    } else {
                        let js = format!("window.winbudsDone({is_uninstall});");
                        let _ = webview.evaluate_script(&js);
                    }
                }
                UserEvent::Error(err) => {
                    *busy.lock().unwrap() = false;
                    let js = format!(
                        "window.winbudsError({});",
                        serde_json::to_string(&err).unwrap_or_else(|_| "\"Unknown error\"".into())
                    );
                    let _ = webview.evaluate_script(&js);
                }
            },
            _ => {}
        }
    });
}

fn spawn_worker(opts: SetupOptions, desktop: bool, startup: bool, proxy: EventLoopProxy<UserEvent>) {
    thread::spawn(move || {
        let res = if opts.uninstall {
            engine::run_uninstall(&opts, |pct, msg| {
                let _ = proxy.send_event(UserEvent::Progress(pct, msg.to_string()));
            })
        } else {
            engine::run_install(&opts, desktop, startup, |pct, msg| {
                let _ = proxy.send_event(UserEvent::Progress(pct, msg.to_string()));
            })
        };

        match res {
            Ok(()) => {
                let _ = proxy.send_event(UserEvent::Done(opts.uninstall));
            }
            Err(e) => {
                let _ = proxy.send_event(UserEvent::Error(e));
            }
        }
    });
}

fn center_window(window: &tao::window::Window) {
    if let Some(monitor) = window.current_monitor() {
        let m_size = monitor.size();
        let m_pos = monitor.position();
        let w_size = window.outer_size();
        let x = m_pos.x + ((m_size.width as i32 - w_size.width as i32) / 2);
        let y = m_pos.y + ((m_size.height as i32 - w_size.height as i32) / 2);
        window.set_outer_position(PhysicalPosition::new(x, y));
    }
}

fn apply_windows11_mica(hwnd: HWND) {
    unsafe {
        let margins = MARGINS {
            cxLeftWidth: -1,
            cxRightWidth: -1,
            cyTopHeight: -1,
            cyBottomHeight: -1,
        };
        let _ = DwmExtendFrameIntoClientArea(hwnd, &margins);

        let dark: i32 = 1;
        let _ = DwmSetWindowAttribute(
            hwnd,
            DWMWA_USE_IMMERSIVE_DARK_MODE as u32,
            &dark as *const _ as *const _,
            std::mem::size_of::<i32>() as u32,
        );

        let corner: i32 = DWMWCP_ROUND;
        let _ = DwmSetWindowAttribute(
            hwnd,
            DWMWA_WINDOW_CORNER_PREFERENCE as u32,
            &corner as *const _ as *const _,
            std::mem::size_of::<i32>() as u32,
        );

        let mica: i32 = DWMSBT_TABBEDWINDOW;
        let _ = DwmSetWindowAttribute(
            hwnd,
            DWMWA_SYSTEMBACKDROP_TYPE as u32,
            &mica as *const _ as *const _,
            std::mem::size_of::<i32>() as u32,
        );
    }
}

fn html_escape(s: &str) -> String {
    s.replace('&', "&amp;")
        .replace('<', "&lt;")
        .replace('>', "&gt;")
        .replace('"', "&quot;")
}

fn encode_base64(input: &[u8]) -> String {
    const TABLE: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::with_capacity(input.len().div_ceil(3) * 4);
    for chunk in input.chunks(3) {
        let b0 = chunk[0] as u32;
        let b1 = if chunk.len() > 1 { chunk[1] as u32 } else { 0 };
        let b2 = if chunk.len() > 2 { chunk[2] as u32 } else { 0 };
        let triple = (b0 << 16) | (b1 << 8) | b2;
        out.push(TABLE[((triple >> 18) & 0x3F) as usize] as char);
        out.push(TABLE[((triple >> 12) & 0x3F) as usize] as char);
        out.push(if chunk.len() > 1 {
            TABLE[((triple >> 6) & 0x3F) as usize] as char
        } else {
            '='
        });
        out.push(if chunk.len() > 2 {
            TABLE[(triple & 0x3F) as usize] as char
        } else {
            '='
        });
    }
    out
}
