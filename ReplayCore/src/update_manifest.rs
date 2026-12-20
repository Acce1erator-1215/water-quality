//! Decode release metadata only. The host validates and installs packages.
use serde::{Deserialize, Serialize};

#[derive(Deserialize, Serialize)]
pub(super) struct Manifest {
    tag_name: Option<String>,
    draft: Option<bool>,
    prerelease: Option<bool>,
    assets: Option<Vec<Asset>>,
}

#[derive(Deserialize, Serialize)]
struct Asset {
    name: Option<String>,
    digest: Option<String>,
    size: Option<i64>,
    browser_download_url: Option<String>,
}

pub(super) fn read(input: &[u8]) -> Option<Manifest> {
    if input.len() > 1_000_000 {
        return None;
    }
    let manifest: Manifest = serde_json::from_slice(input).ok()?;
    if manifest
        .assets
        .as_ref()
        .is_some_and(|assets| assets.len() > 128)
    {
        return None;
    }
    Some(manifest)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn projects_only_metadata_and_rejects_incompatible_field_types() {
        let response = br#"{"tag_name":"v2.6.0","draft":false,"assets":[{"name":"sample.zip","size":20,"unused":{"a":4}}]}"#;
        let projected = read(response).unwrap();
        assert_eq!(projected.tag_name.as_deref(), Some("v2.6.0"));
        assert_eq!(projected.assets.unwrap()[0].size, Some(20));
        assert!(read(br#"{"draft":"false"}"#).is_none());
        assert!(read(br#"{"tag_name":"v2.6.0","tag_name":"v3.0.0"}"#).is_none());
    }
}
