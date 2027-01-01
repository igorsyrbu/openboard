mod mcp;
mod oauth;

use axum::{
    Router,
    extract::DefaultBodyLimit,
    routing::{get, post},
};
use openboard_core::ProjectStore;
use std::{
    collections::HashMap,
    io::BufRead,
    sync::{Arc, Mutex},
};
use url::Url;

type Shared = Arc<Mutex<App>>;
struct App {
    origin: String,
    callback: String,
    store: Arc<ProjectStore>,
    auth: oauth::Auth,
}

struct Grant {
    id: String,
    projects: HashMap<String, bool>,
    claims: Mutex<HashMap<String, String>>,
}

impl App {
    fn command(&mut self, line: &str) -> Result<(), &'static str> {
        self.auth.expire();
        let parts: Vec<_> = line.split_whitespace().collect();
        match parts.as_slice() {
            ["pair", keys @ ..] if !keys.is_empty() => {
                let all = self
                    .store
                    .projects(false)
                    .map_err(|_| "store unavailable")?;
                let mut projects = HashMap::new();
                for key in keys {
                    let (key, write) = key
                        .strip_suffix(":write")
                        .map_or((*key, false), |k| (k, true));
                    let project = all
                        .iter()
                        .find(|p| p.key == key)
                        .ok_or("unknown project key")?;
                    projects.insert(project.id.clone(), write);
                }
                let id = oauth::secret()[..16].to_ascii_lowercase();
                let secret = oauth::secret();
                self.auth.pair.insert(
                    secret.clone(),
                    oauth::expires(
                        300,
                        Grant {
                            id: id.clone(),
                            projects,
                            claims: Mutex::default(),
                        },
                    ),
                );
                println!(
                    "Grant {id} for {} via {}. Single-use pairing secret (5 min): {secret}",
                    keys.join(" "),
                    self.callback
                );
            }
            ["revoke", id] => {
                self.auth.revoke(id);
                println!("Revoked or absent");
            }
            ["list"] => self.auth.list(),
            ["stop"] => std::process::exit(0),
            _ => return Err("pair KEY [KEY:write ...] | list | revoke ID | stop"),
        }
        Ok(())
    }
}

fn valid_url(s: &str) -> bool {
    Url::parse(s).is_ok_and(|u| {
        u.as_str() == s
            && u.username().is_empty()
            && u.password().is_none()
            && u.query().is_none()
            && u.fragment().is_none()
            && (u.scheme() == "https"
                || (u.scheme() == "http" && u.host_str() == Some("127.0.0.1")))
    })
}

#[tokio::main]
async fn main() -> Result<(), Box<dyn std::error::Error>> {
    let args: Vec<_> = std::env::args().collect();
    let [_, file, origin, callback] = args.as_slice() else {
        return Err("usage: openboard-connect STORE ORIGIN CALLBACK".into());
    };
    if !std::path::Path::new(file).is_file()
        || !valid_url(&format!("{origin}/"))
        || Url::parse(origin)?.origin().ascii_serialization() != *origin
        || !valid_url(callback)
        || (origin.starts_with("http:") && origin != "http://127.0.0.1:8787")
    {
        return Err(
            "expected existing store, HTTPS origin without trailing slash and exact callback URL"
                .into(),
        );
    }
    let listener = tokio::net::TcpListener::bind("127.0.0.1:8787").await?;
    let state = Arc::new(Mutex::new(App {
        store: ProjectStore::open(file.clone())?,
        origin: origin.clone(),
        callback: callback.clone(),
        auth: Default::default(),
    }));
    let console = state.clone();
    println!("MCP {origin}/mcp | pair KEY [KEY:write ...] | list | revoke ID | stop");
    std::thread::spawn(move || {
        for line in std::io::stdin().lock().lines().map_while(Result::ok) {
            if let Err(e) = console.lock().unwrap().command(&line) {
                eprintln!("{e}");
            }
        }
        std::process::exit(0);
    });
    let router = Router::new()
        .route(
            "/.well-known/oauth-protected-resource/mcp",
            get(oauth::resource),
        )
        .route(
            "/.well-known/oauth-protected-resource",
            get(oauth::resource),
        )
        .route(
            "/.well-known/oauth-authorization-server",
            get(oauth::metadata),
        )
        .route("/register", post(oauth::register))
        .route("/authorize", get(oauth::authorize).post(oauth::approve))
        .route("/token", post(oauth::token))
        .route("/mcp", post(mcp::handle))
        .layer(DefaultBodyLimit::max(32768))
        .layer(axum::middleware::from_fn(oauth::headers))
        .with_state(state);
    axum::serve(listener, router).await?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_https_or_loopback_without_credentials_or_fragments() {
        assert!(valid_url("https://example.org/callback"));
        assert!(valid_url("http://127.0.0.1:9999/callback"));
        for url in [
            "http://example.org/callback",
            "https://user@example.org/path",
            "https://example.org/path#fragment",
            "https://example.org/path?code=x",
        ] {
            assert!(!valid_url(url));
        }
    }

    #[test]
    fn expiry_and_revocation_remove_only_the_target_grant() {
        let dir = tempfile::tempdir().unwrap();
        let db = dir.path().join("sample.sqlite");
        let store = ProjectStore::open(db.to_str().unwrap().to_owned()).unwrap();
        let project = store.create_project("Example".to_owned()).unwrap();
        let mut app = App {
            store,
            origin: String::new(),
            callback: String::new(),
            auth: Default::default(),
        };
        assert!(app.command("pair UNKNOWN").is_err());
        app.command(&format!("pair {}", project.key)).unwrap();
        let (_, (_, grant)) = app.auth.pair.drain().next().unwrap();
        assert!(!grant.projects[&project.id]);
        app.auth
            .access
            .insert("expired".into(), oauth::expires(0, grant));
        app.command(&format!("pair {}:write", project.key)).unwrap();
        assert!(app.auth.access.is_empty());
        app.auth.revoke("other");
        let id = app.auth.pair.values().next().unwrap().1.id.clone();
        app.auth.revoke(&id);
        assert!(app.auth.pair.is_empty());
    }
}
