use crate::{Grant, Shared};
use axum::{
    Form, Json,
    extract::{Query, Request, State},
    http::{HeaderMap, StatusCode},
    middleware::Next,
    response::{Html, IntoResponse, Redirect, Response},
};
use base64::{Engine, engine::general_purpose::URL_SAFE_NO_PAD as B64};
use serde::Deserialize;
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    collections::HashMap,
    time::{Duration, Instant},
};

pub fn secret() -> String {
    B64.encode(rand::random::<[u8; 32]>())
}
type Entries<T> = HashMap<String, (Instant, T)>;
pub fn expires<T>(seconds: u64, item: T) -> (Instant, T) {
    (Instant::now() + Duration::from_secs(seconds), item)
}
#[derive(Default)]
pub struct Auth {
    pub pair: Entries<Grant>,
    pending: Entries<Authorization>,
    codes: Entries<(Authorization, Grant)>,
    pub access: Entries<Grant>,
}

impl Auth {
    pub fn expire(&mut self) {
        let now = Instant::now();
        self.pair.retain(|_, v| v.0 > now);
        self.pending.retain(|_, v| v.0 > now);
        self.codes.retain(|_, v| v.0 > now);
        self.access.retain(|_, v| v.0 > now);
    }
    pub fn revoke(&mut self, id: &str) {
        self.pair.retain(|_, (_, g)| g.id != id);
        self.codes.retain(|_, (_, (_, g))| g.id != id);
        self.access.retain(|_, (_, g)| g.id != id);
    }
    pub fn list(&self) {
        for (_, g) in self.pair.values().chain(self.access.values()) {
            println!("{} {} projects", g.id, g.projects.len());
        }
        for (_, (_, g)) in self.codes.values() {
            println!("{} awaiting exchange", g.id);
        }
    }
}

pub async fn headers(req: Request, next: Next) -> Response {
    let mut r = next.run(req).await;
    for (k, v) in [
        ("cache-control", "no-store"),
        ("referrer-policy", "no-referrer"),
        ("x-content-type-options", "nosniff"),
        (
            "content-security-policy",
            "default-src 'none'; frame-ancestors 'none'; base-uri 'none'",
        ),
    ] {
        r.headers_mut().insert(k, v.parse().unwrap());
    }
    r
}
pub async fn resource(State(s): State<Shared>) -> Json<Value> {
    let a = s.lock().unwrap();
    Json(
        json!({"resource":format!("{}/mcp",a.origin),"authorization_servers":[a.origin],"scopes_supported":["board"]}),
    )
}
pub async fn metadata(State(s): State<Shared>) -> Json<Value> {
    let a = s.lock().unwrap();
    let o = &a.origin;
    Json(
        json!({"issuer":o,"authorization_endpoint":format!("{o}/authorize"),"token_endpoint":format!("{o}/token"),
        "registration_endpoint":format!("{o}/register"),"response_types_supported":["code"],"grant_types_supported":["authorization_code"],
        "token_endpoint_auth_methods_supported":["none"],"code_challenge_methods_supported":["S256"],"scopes_supported":["board"]}),
    )
}

type Error = (StatusCode, Json<Value>);
fn invalid() -> Error {
    (
        StatusCode::BAD_REQUEST,
        Json(json!({"error":"invalid_request"})),
    )
}
pub async fn register(
    State(s): State<Shared>,
    Json(body): Json<Value>,
) -> Result<impl IntoResponse, Error> {
    let a = s.lock().unwrap();
    if body["redirect_uris"] != json!([a.callback])
        || body
            .get("token_endpoint_auth_method")
            .is_some_and(|v| v != "none")
    {
        return Err(invalid());
    }
    // One preconfigured public client. Registration never adds a redirect.
    Ok((
        StatusCode::CREATED,
        Json(
            json!({"client_id":"connect","redirect_uris":[a.callback],"token_endpoint_auth_method":"none","grant_types":["authorization_code"],"response_types":["code"]}),
        ),
    ))
}

#[derive(Deserialize)]
pub struct Authorization {
    response_type: String,
    client_id: String,
    redirect_uri: String,
    state: String,
    code_challenge_method: String,
    code_challenge: String,
    resource: String,
    scope: Option<String>,
}
pub async fn authorize(
    State(s): State<Shared>,
    Query(q): Query<Authorization>,
) -> Result<Html<String>, Error> {
    let mut a = s.lock().unwrap();
    a.auth.expire();
    if q.client_id != "connect"
        || q.response_type != "code"
        || q.redirect_uri != a.callback
        || q.state.is_empty()
        || q.resource != format!("{}/mcp", a.origin)
        || q.scope.as_deref().is_some_and(|v| v != "board")
        || q.code_challenge_method != "S256"
        || B64
            .decode(&q.code_challenge)
            .map_or(true, |b| b.len() != 32)
    {
        return Err(invalid());
    }
    while a.auth.pending.len() >= 128 {
        let Some(oldest) = a
            .auth
            .pending
            .iter()
            .min_by_key(|(_, (exp, _))| *exp)
            .map(|(k, _)| k.clone())
        else {
            break;
        };
        a.auth.pending.remove(&oldest);
    }
    let nonce = secret();
    a.auth.pending.insert(nonce.clone(), expires(300, q));
    let callback = a
        .callback
        .replace('&', "&amp;")
        .replace('<', "&lt;")
        .replace('>', "&gt;");
    Ok(Html(format!(
        r#"<title>OpenBoard Connect</title><h1>Authorize {callback}</h1>
    <p>Only continue if you started this connection. Run pair in your local console.
    Check the projects and write permissions there before granting one hour of access.</p>
    <form method="post" action="/authorize"><input type="hidden" name="nonce" value="{nonce}">
    <label>One-time pairing secret <input type="password" name="secret" autocomplete="off" required></label>
    <button>Grant access</button></form>"#
    )))
}

#[derive(Deserialize)]
pub struct Approval {
    nonce: String,
    secret: String,
}
pub async fn approve(
    State(s): State<Shared>,
    headers: HeaderMap,
    Form(f): Form<Approval>,
) -> Result<Redirect, Error> {
    let mut a = s.lock().unwrap();
    if headers.get("origin").and_then(|v| v.to_str().ok()) != Some(a.origin.as_str()) {
        return Err(invalid());
    }
    a.auth.expire();
    let (_, q) = a.auth.pending.remove(&f.nonce).ok_or_else(invalid)?;
    let (_, grant) = a.auth.pair.remove(&f.secret).ok_or_else(invalid)?;
    let code = secret();
    let mut url = url::Url::parse(&a.callback).map_err(|_| invalid())?;
    url.query_pairs_mut()
        .append_pair("code", &code)
        .append_pair("state", &q.state);
    a.auth.codes.insert(code, expires(60, (q, grant)));
    Ok(Redirect::to(url.as_str()))
}

#[derive(Deserialize)]
pub struct Exchange {
    grant_type: String,
    client_id: String,
    redirect_uri: String,
    code: String,
    code_verifier: String,
    resource: String,
}
pub async fn token(State(s): State<Shared>, Form(f): Form<Exchange>) -> Result<Json<Value>, Error> {
    let mut a = s.lock().unwrap();
    a.auth.expire();
    let err = || {
        (
            StatusCode::BAD_REQUEST,
            Json(json!({"error":"invalid_grant"})),
        )
    };
    let (_, (q, g)) = a.auth.codes.remove(&f.code).ok_or_else(err)?;
    if f.grant_type != "authorization_code"
        || f.client_id != q.client_id
        || f.redirect_uri != q.redirect_uri
        || f.resource != q.resource
        || !(43..=128).contains(&f.code_verifier.len())
        || !f
            .code_verifier
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || b"-._~".contains(&b))
        || B64.encode(Sha256::digest(f.code_verifier.as_bytes())) != q.code_challenge
    {
        return Err(err());
    }
    let token = secret();
    a.auth.access.insert(token.clone(), expires(3600, g));
    Ok(Json(
        json!({"access_token":token,"token_type":"Bearer","expires_in":3600,"scope":"board"}),
    ))
}

#[cfg(test)]
mod tests {
    use super::*;
    use openboard_core::ProjectStore;
    use std::sync::{Arc, Mutex};

    #[tokio::test]
    async fn authorize_evicts_oldest_pending_entry_instead_of_blocking() {
        let dir = tempfile::tempdir().unwrap();
        let db = dir.path().join("sample.sqlite");
        let store = ProjectStore::open(db.to_str().unwrap().to_owned()).unwrap();
        let state = Arc::new(Mutex::new(crate::App {
            origin: "https://example.org".to_owned(),
            callback: "https://example.org/cb".to_owned(),
            store,
            auth: Default::default(),
        }));
        let challenge = B64.encode(Sha256::digest(
            b"a-valid-pkce-verifier-of-sufficient-length-123456",
        ));
        let make_query = |i: usize| Authorization {
            response_type: "code".to_owned(),
            client_id: "connect".to_owned(),
            redirect_uri: "https://example.org/cb".to_owned(),
            state: format!("state-{i}"),
            code_challenge_method: "S256".to_owned(),
            code_challenge: challenge.clone(),
            resource: "https://example.org/mcp".to_owned(),
            scope: Some("board".to_owned()),
        };

        // Pre-populate 128 pending entries with distinct monotonic deadlines so entry 0 is strictly oldest.
        {
            let mut app = state.lock().unwrap();
            let base = Instant::now() + Duration::from_secs(100);
            for i in 0..128 {
                app.auth.pending.insert(
                    format!("nonce-{i}"),
                    (base + Duration::from_millis(i as u64), make_query(i)),
                );
            }
        }

        // The 129th authorize call must succeed and evict nonce-0 rather than failing.
        let res = authorize(State(Arc::clone(&state)), Query(make_query(128))).await;
        assert!(res.is_ok());
        let app = state.lock().unwrap();
        assert_eq!(app.auth.pending.len(), 128);
        assert!(!app.auth.pending.contains_key("nonce-0"));
        assert!(app.auth.pending.contains_key("nonce-1"));
        assert!(
            app.auth
                .pending
                .values()
                .any(|(_, q)| q.state == "state-128")
        );
    }
}
