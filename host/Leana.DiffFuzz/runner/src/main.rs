//! Loads one sBPF program into LiteSVM and runs it once per stdin line.
//!
//! Usage: `leana-litesvm-runner <program.so>`
//!
//! Each input line is the hex content of the program's single writable account.
//! The replies on stdout, one line each:
//!   `loaded` or `rejected <loader error>`   once, for the program itself
//!   `returned <cu> <account hex>`           the program returned 0
//!   `code <cu> <status>`                    the program returned this non-zero status
//!   `aborted <cu>`                          the program called `abort`
//!   `faulted <cu> <error and logs>`         anything else, such as an access violation
//!
//! A program that Agave refuses to load is a normal answer, so the exit code stays 0.
//! It is non-zero only when the runner itself could not do its job.

use {
    litesvm::{types::FailedTransactionMetadata, LiteSVM},
    solana_account::{Account, ReadableAccount},
    solana_address::Address,
    solana_compute_budget::compute_budget::ComputeBudget,
    solana_instruction::{AccountMeta, Instruction},
    solana_instruction_error::InstructionError,
    solana_keypair::Keypair,
    solana_message::Message,
    solana_signer::Signer,
    solana_transaction::Transaction,
    solana_transaction_error::TransactionError,
    std::{
        error::Error,
        io::{self, BufRead, Write},
    },
};

/// Solana's per-transaction maximum, so a long loop is judged against the real ceiling.
const MAX_COMPUTE_UNITS: u64 = 1_400_000;

// `SealevelInput.fs` builds the native program's input from these three.
const PROGRAM_ID: Address = Address::new_from_array([0x50; 32]);
const ACCOUNT_KEY: Address = Address::new_from_array([0x41; 32]);
/// More than any rent minimum for the small accounts used here.
const ACCOUNT_LAMPORTS: u64 = 10_000_000_000;

/// Agave reports a return value of 2^32 as custom code 0, because 0 itself means success.
const CUSTOM_ZERO: u64 = 1 << 32;
/// How Agave words the `abort` syscall. The whole log line is compared: a program can log this text,
/// but only behind a `Program log: ` prefix.
const ABORT_MESSAGE: &str = "SBF program panicked";

fn main() -> Result<(), Box<dyn Error>> {
    let path = std::env::args()
        .nth(1)
        .ok_or("usage: leana-litesvm-runner <program.so>")?;
    let program = std::fs::read(path)?;
    let mut out = io::stdout().lock();

    let mut session = Session::new()?;
    if let Err(error) = session.svm.add_program(PROGRAM_ID, &program) {
        writeln!(out, "rejected {}", one_line(&error.to_string()))?;
        return Ok(());
    }
    writeln!(out, "loaded")?;

    for line in io::stdin().lock().lines() {
        let reply = session.run(hex::decode(line?)?)?;
        writeln!(out, "{reply}")?;
    }
    Ok(())
}

struct Session {
    svm: LiteSVM,
    payer: Keypair,
}

impl Session {
    fn new() -> Result<Self, Box<dyn Error>> {
        let budget = ComputeBudget {
            compute_unit_limit: MAX_COMPUTE_UNITS,
            ..ComputeBudget::new_with_defaults(false)
        };
        let mut svm = LiteSVM::default()
            .with_mainnet_features()
            .with_builtins()
            .with_lamports(u64::MAX / 2)
            .with_sysvars()
            .with_feature_accounts()
            .with_compute_budget(budget)
            .with_sigverify(false)
            .with_blockhash_check(false)
            // Identical inputs must run again, not be refused as duplicate transactions.
            .with_transaction_history(0);
        let payer = Keypair::new();
        svm.airdrop(&payer.pubkey(), ACCOUNT_LAMPORTS)
            .map_err(|failure| failure.err)?;
        Ok(Self { svm, payer })
    }

    fn run(&mut self, data: Vec<u8>) -> Result<String, Box<dyn Error>> {
        let account = Account {
            lamports: ACCOUNT_LAMPORTS,
            data,
            owner: PROGRAM_ID,
            ..Account::default()
        };
        self.svm.set_account(ACCOUNT_KEY, account)?;
        let instruction = Instruction {
            program_id: PROGRAM_ID,
            accounts: vec![AccountMeta::new(ACCOUNT_KEY, false)],
            data: vec![],
        };
        let message = Message::new(&[instruction], Some(&self.payer.pubkey()));
        let transaction = Transaction::new(&[&self.payer], message, self.svm.latest_blockhash());

        match self.svm.simulate_transaction(transaction) {
            Ok(success) => {
                let (_, after) = success
                    .post_accounts
                    .iter()
                    .find(|(address, _)| *address == ACCOUNT_KEY)
                    .ok_or("the program's account is missing from the result")?;
                let cu = success.meta.compute_units_consumed;
                Ok(format!("returned {cu} {}", hex::encode(after.data())))
            }
            Err(failure) => Ok(describe_failure(&failure)),
        }
    }
}

fn describe_failure(failure: &FailedTransactionMetadata) -> String {
    let cu = failure.meta.compute_units_consumed;
    match &failure.err {
        TransactionError::InstructionError(0, InstructionError::Custom(code)) => {
            let status = if *code == 0 { CUSTOM_ZERO } else { u64::from(*code) };
            format!("code {cu} {status}")
        }
        _ if failure.meta.logs.contains(&format!("Program {PROGRAM_ID} failed: {ABORT_MESSAGE}")) => {
            format!("aborted {cu}")
        }
        error => {
            let text = format!("{error}: {}", failure.meta.logs.join(" | "));
            format!("faulted {cu} {}", one_line(&text))
        }
    }
}

fn one_line(text: &str) -> String {
    text.replace(['\r', '\n'], " ")
}
