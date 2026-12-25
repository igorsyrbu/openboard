use std::env;
use std::fs;
use std::path::Path;

const GUIDE_END: &str = "<!-- The app's built-in guide";

fn main() {
    let manifest_dir = env::var("CARGO_MANIFEST_DIR").unwrap();
    let agents_path = Path::new(&manifest_dir).join("../AGENTS.md");
    println!("cargo:rerun-if-changed=../AGENTS.md");

    let raw = fs::read_to_string(&agents_path).expect("failed to read AGENTS.md");
    let guide = raw.split(GUIDE_END).next().unwrap_or(&raw).trim_end();
    let out_dir = env::var("OUT_DIR").unwrap();
    fs::write(Path::new(&out_dir).join("agent_guide.txt"), guide).expect("failed to write agent_guide.txt");
}
