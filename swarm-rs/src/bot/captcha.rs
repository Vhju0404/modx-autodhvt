use std::collections::VecDeque;

use crate::bot::fsm::OutboundMsg;
use crate::bot::rules::{
    is_fatal_captcha_error, should_retry_captcha, CAPTCHA_FATAL_BACKOFF_MS, CAPTCHA_MAX_STUCK_MS,
    CAPTCHA_SETTLE_HOLD_MS,
};
use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;

/// Quản lý khóa cứng FSM khi xuất hiện Captcha: 450ms settle, 4.5s/7s/15s retry gate (tối đa 4 lần), 35s stuck relog.
#[derive(Default)]
pub struct CaptchaGuard {
    last_seq: u64,
    sent_ms: i64,
    answer_recv_ms: i64,
    fatal_until_ms: i64,
    retries: u8,
    active_since_ms: i64,
    clear_hold_until_ms: i64,
    answer_queue: VecDeque<char>,
    last_char_ms: i64,
}

impl CaptchaGuard {
    pub fn on_answer(&mut self, ans: &str, now_ms: i64) {
        self.answer_queue.clear();
        for ch in ans.trim().chars() {
            if ch.is_ascii_alphanumeric() {
                self.answer_queue.push_back(ch);
            }
        }
        if !self.answer_queue.is_empty() {
            self.answer_recv_ms = now_ms;
        }
    }

    pub fn on_error(&mut self, err: &str, now_ms: i64) {
        self.answer_recv_ms = 0;
        if is_fatal_captcha_error(err) {
            self.fatal_until_ms = now_ms + CAPTCHA_FATAL_BACKOFF_MS;
        }
    }

    pub fn enqueue_answer_compat(&mut self, ans: &str) {
        self.on_answer(ans, self.sent_ms.max(1));
    }

    pub fn tick(
        &mut self,
        st: &SessionState,
        auto_captcha: bool,
        now_ms: i64,
        out_pkts: &mut Vec<Packet>,
        outbound: &mut Vec<OutboundMsg>,
        fsm_state: &mut String,
        status_text: &mut String,
        force_reconnect_reason: &mut Option<String>,
    ) -> bool {
        let has_captcha = st.captcha.is_some() || !self.answer_queue.is_empty();
        if has_captcha {
            if self.active_since_ms == 0 {
                self.active_since_ms = now_ms;
            }
            if now_ms - self.active_since_ms >= CAPTCHA_MAX_STUCK_MS {
                self.active_since_ms = 0;
                self.clear_hold_until_ms = 0;
                self.answer_queue.clear();
                let msg = "Captcha kẹt quá 35s — tự kết nối lại lấy ảnh mới".to_string();
                *fsm_state = "Reconnect".into();
                *status_text = msg.clone();
                *force_reconnect_reason = Some(msg);
                return true;
            }
            *fsm_state = "Captcha".into();
            *status_text = "Đang giải Captcha — tạm khóa ĐHVT...".into();

            if let Some(cap) = st.captcha.as_ref() {
                if auto_captcha {
                    if cap.seq != self.last_seq {
                        self.last_seq = cap.seq;
                        self.sent_ms = now_ms;
                        self.answer_recv_ms = 0;
                        self.retries = 0;
                        outbound.push(OutboundMsg::Captcha {
                            request_id: format!("cap_{}_0", cap.seq),
                            png_bytes: cap.png_bytes.clone(),
                            hint: cap.challenge.clone(),
                        });
                    } else if should_retry_captcha(
                        true,
                        self.answer_queue.len(),
                        self.retries,
                        now_ms,
                        self.sent_ms,
                        self.answer_recv_ms,
                        self.fatal_until_ms,
                    ) {
                        self.retries += 1;
                        self.sent_ms = now_ms;
                        self.answer_recv_ms = 0;
                        outbound.push(OutboundMsg::Captcha {
                            request_id: format!("cap_{}_{}", cap.seq, self.retries),
                            png_bytes: cap.png_bytes.clone(),
                            hint: cap.challenge.clone(),
                        });
                    }
                }
                if !self.answer_queue.is_empty() && now_ms - self.last_char_ms >= 150 {
                    if let Some(ch) = self.answer_queue.pop_front() {
                        self.last_char_ms = now_ms;
                        out_pkts.push(tx::mob_captcha_char(ch));
                    }
                }
            } else {
                self.answer_queue.clear();
            }
            return true;
        }

        if self.active_since_ms > 0 {
            self.active_since_ms = 0;
            self.answer_recv_ms = 0;
            self.retries = 0;
            self.clear_hold_until_ms = now_ms + CAPTCHA_SETTLE_HOLD_MS;
        }
        if self.clear_hold_until_ms > 0 && now_ms < self.clear_hold_until_ms {
            *fsm_state = "CaptchaSettle".into();
            *status_text = "Captcha vừa nổ — chờ ổn định...".into();
            return true;
        }
        self.clear_hold_until_ms = 0;
        false
    }
}
