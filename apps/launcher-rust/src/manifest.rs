use anyhow::Result;
use serde::Deserialize;
use std::fs;
use std::path::Path;

/// Representa um arquivo que precisa existir na instancia, com origem e prova de integridade.
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
pub struct ManifestFileEntry {
    #[serde(rename = "path")]
    pub path: String,
    #[serde(rename = "url", default)]
    pub url: String,
    #[serde(rename = "size")]
    pub size: u64,
    #[serde(rename = "sha256", default)]
    pub sha256: String,
    #[serde(rename = "sha512", default)]
    pub sha512: String,
    #[serde(rename = "isRequired", default = "default_true")]
    pub is_required: bool,
}

fn default_true() -> bool {
    true
}

/// Dados de proveniência do manifest (opcional).
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
pub struct Provenance {
    #[serde(rename = "source")]
    pub source: String,
    #[serde(rename = "createdAt")]
    pub created_at: String,
}

/// Manifest determinístico de uma instancia (<c>instance.json</c>).
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
pub struct LauncherManifest {
    #[serde(rename = "schemaVersion")]
    pub schema_version: u32,
    #[serde(rename = "instanceId", default)]
    pub instance_id: String,
    #[serde(rename = "instanceName", default)]
    pub instance_name: String,
    #[serde(rename = "minecraftVersion", default)]
    pub minecraft_version: String,
    #[serde(rename = "loader", default = "default_loader")]
    pub loader: String,
    #[serde(rename = "loaderVersion", default)]
    pub loader_version: Option<String>,
    #[serde(rename = "javaMajorVersion", default)]
    pub java_major_version: Option<u32>,
    #[serde(rename = "files")]
    pub files: Vec<ManifestFileEntry>,
    #[serde(rename = "isPinned", default)]
    pub is_pinned: bool,
    #[serde(rename = "lastVerifiedAt", default)]
    pub last_verified_at: Option<String>,
    #[serde(rename = "contentHash", default)]
    pub content_hash: Option<String>,
    #[serde(default)]
    pub provenance: Option<Provenance>,
}

fn default_loader() -> String {
    "vanilla".to_string()
}

impl Default for ManifestFileEntry {
    fn default() -> Self {
        Self {
            path: "".into(),
            url: "".into(),
            size: 0,
            sha256: "".into(),
            sha512: "".into(),
            is_required: true,
        }
    }
}

impl Default for LauncherManifest {
    fn default() -> Self {
        Self {
            schema_version: 0,
            instance_id: "".into(),
            instance_name: "".into(),
            minecraft_version: "".into(),
            loader: "vanilla".into(),
            loader_version: None,
            java_major_version: None,
            files: Vec::new(),
            is_pinned: false,
            last_verified_at: None,
            content_hash: None,
            provenance: None,
        }
    }
}

impl LauncherManifest {
    /// Constrói o manifest a partir de uma string JSON.
    pub fn from_json(json: &str) -> Result<Self> {
        serde_json::from_str(json).map_err(|e| anyhow::anyhow!(e))
    }

    /// Carrega o manifest a partir de um caminho de arquivo.
    pub fn load(path: &Path) -> Result<Self> {
        let content = fs::read_to_string(path)?;
        Self::from_json(&content)
    }

    /// Retorna o nome da instancia, ou o ID se o nome estiver vazio.
    pub fn display_name(&self) -> &str {
        if !self.instance_name.is_empty() {
            &self.instance_name
        } else {
            &self.instance_id
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::env;

    #[test]
    fn test_manifest_complete() {
        let json = r#"
        {
            "schemaVersion": 1,
            "instanceId": "inst123",
            "instanceName": "MyModpack",
            "minecraftVersion": "1.20.1",
            "loader": "fabric",
            "loaderVersion": "0.10.0",
            "javaMajorVersion": 17,
            "files": [
                {
                    "path": "mods/abc.jar",
                    "url": "https://example.com/abc.jar",
                    "size": 12345,
                    "sha256": "abcdef...",
                    "sha512": "ghijkl..."
                }
            ],
            "isPinned": false,
            "lastVerifiedAt": "2026-01-01T00:00:00Z",
            "contentHash": "content123",
            "provenance": {
                "source": "downloader",
                "createdAt": "2026-01-01T00:00:00Z"
            }
        }"#;
        let manifest = LauncherManifest::from_json(json).unwrap();
        assert_eq!(manifest.instance_id, "inst123");
        assert_eq!(manifest.instance_name, "MyModpack");
        assert_eq!(manifest.loader, "fabric");
        assert_eq!(manifest.java_major_version, Some(17));
        assert_eq!(manifest.files.len(), 1);
        assert_eq!(manifest.display_name(), "MyModpack");
    }

    #[test]
    fn test_manifest_minimal_required() {
        let json = r#"
        {
            "schemaVersion": 1,
            "instanceId": "inst456",
            "instanceName": "",
            "minecraftVersion": "1.20.1",
            "loader": "vanilla",
            "files": []
        }"#;
        let manifest = LauncherManifest::from_json(json).unwrap();
        assert_eq!(manifest.instance_id, "inst456");
        assert_eq!(manifest.instance_name, "");
        assert_eq!(manifest.display_name(), "inst456");
        assert!(!manifest.is_pinned);
        assert!(manifest.last_verified_at.is_none());
        assert!(manifest.content_hash.is_none());
    }

    #[test]
    fn test_manifest_invalid_json() {
        let json = r#"invalid json"#;
        let result = LauncherManifest::from_json(json);
        assert!(result.is_err());
    }

    #[test]
    fn test_manifest_missing_fields() {
        let json = r#"
        {
            "schemaVersion": 1,
            "instanceId": "inst789",
            "instanceName": "TestInstance",
            "minecraftVersion": "1.20.1",
            "loader": "forge",
            "files": [
                {
                    "path": "mods/test.jar",
                    "size": 54321
                }
            ]
        }"#;
        let manifest = LauncherManifest::from_json(json).unwrap();
        assert_eq!(manifest.instance_id, "inst789");
        assert_eq!(manifest.instance_name, "TestInstance");
        assert_eq!(manifest.loader, "forge");
        assert_eq!(manifest.java_major_version, None);
        assert_eq!(manifest.files.len(), 1);
        assert!(!manifest.is_pinned);
        assert!(manifest.last_verified_at.is_none());
        assert!(manifest.content_hash.is_none());
        assert_eq!(manifest.display_name(), "TestInstance");
    }

    #[test]
    fn test_manifest_load_from_path() {
        let temp_dir = env::temp_dir();
        let file_path = temp_dir.join("test_manifest.json");
        std::fs::write(&file_path, r#"{"schemaVersion": 1, "instanceId": "inst001", "instanceName": "Loaded", "minecraftVersion": "1.20.1", "loader": "vanilla", "files": []}"#).unwrap();
        let manifest = LauncherManifest::load(&file_path).unwrap();
        assert_eq!(manifest.instance_id, "inst001");
        assert_eq!(manifest.instance_name, "Loaded");
    }
}
