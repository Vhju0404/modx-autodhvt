use std::fmt;
use std::fs;
use std::path::Path;

#[derive(Clone)]
pub struct AccountCred {
    pub username: String,
    pub password: String,
}

impl fmt::Debug for AccountCred {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "AccountCred({}|***)", self.username)
    }
}

/// Parse a single credential line supporting `user|pass`, `user:pass`, `user\tpass`,
/// and malformed concatenated lines missing the `|` separator where username is 10 leading digits
/// (e.g. `0999000111dummyPass1234` -> `0999000111` + `dummyPass1234`).
pub fn parse_account_line(raw: &str) -> Option<AccountCred> {
    let line = raw
        .trim()
        .trim_start_matches('\u{feff}')
        .trim_matches(|c| c == '\r' || c == '\n');
    if line.is_empty() || line.starts_with('#') {
        return None;
    }

    for sep in ['|', '\t', ';', ':'] {
        if let Some((u, p)) = line.split_once(sep) {
            let user = u.trim();
            let pass = p.trim();
            if !user.is_empty() && !pass.is_empty() {
                return Some(AccountCred {
                    username: user.to_string(),
                    password: pass.to_string(),
                });
            }
            return None;
        }
    }

    // Fallback for missing separator: 10 leading ASCII digits (e.g. `0999000111<pass>`).
    let bytes = line.as_bytes();
    if bytes.len() >= 14 && bytes[..10].iter().all(|b| b.is_ascii_digit()) && !bytes[10].is_ascii_whitespace() {
        let user = &line[..10];
        let pass = &line[10..];
        if !pass.is_empty() {
            return Some(AccountCred {
                username: user.to_string(),
                password: pass.to_string(),
            });
        }
    }
    None
}

pub fn load_accounts_file(path: &Path) -> std::io::Result<Vec<AccountCred>> {
    let text = fs::read_to_string(path)?;
    let mut out = Vec::new();
    for line in text.lines() {
        if let Some(acc) = parse_account_line(line) {
            out.push(acc);
        }
    }
    Ok(out)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_standard_and_missing_pipe_lines() {
        let a = parse_account_line("0999000222|abc123456789").unwrap();
        assert_eq!(a.username, "0999000222");
        assert_eq!(a.password, "abc123456789");

        let b = parse_account_line("0999000111dummyPass1234").unwrap();
        assert_eq!(b.username, "0999000111");
        assert_eq!(b.password, "dummyPass1234");

        assert!(parse_account_line("").is_none());
        assert!(parse_account_line("# comment").is_none());
        assert!(parse_account_line("badline").is_none());
    }
}
