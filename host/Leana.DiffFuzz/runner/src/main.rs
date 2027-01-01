//! Loads one sBPF program into LiteSVM and runs it twice per stdin line: interpreted and compiled.
//!
//! Usage: `leana-litesvm-runner <program.so> [deploy]`
//!
//! Each input line is the hex content of the program's single writable account.
//! The replies on stdout, one line each:
//!   `loaded` or `rejected <loader error>`   once, for the program itself
//!   `<engine> <result>`                     first `interpreter`, then `jit`, for each input line
//! where the result is one of
//!   `returned <cu> <account hex>`           the program returned 0
//!   `code <cu> <status>`                    the program returned this non-zero status
//!   `aborted <cu>`                          the program called `abort`
//!   `faulted <cu> <error and logs>`         anything else, such as an access violation
//!
//! With `deploy` the program is only deployed through loader v3, and the one reply is
//! `deployed` or `rejected <logs>`.
//!
//! A program that Agave refuses to load is a normal answer, so the exit code stays 0.
//! It is non-zero when the runner itself could not do its job, or a run did not use its engine.

mod deploy;
mod engine;

use {
    engine::{Engine, EngineSwitch, Runs},
    litesvm::{LiteSVM, types::FailedTransactionMetadata},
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
        sync::Arc,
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
    let mut arguments = std::env::args().skip(1);
    let path = arguments
        .next()
        .ok_or("usage: leana-litesvm-runner <program.so> [deploy]")?;
    let program = Arc::new(std::fs::read(path)?);
    let mut out = io::stdout().lock();
    match arguments.next().as_deref() {
        None => {}
        Some("deploy") => {
            writeln!(out, "{}", deploy::deploy(&program)?)?;
            return Ok(());
        }
        Some(mode) => return Err(format!("unknown mode '{mode}'").into()),
    }

    let mut sessions = Vec::new();
    for engine in Engine::ALL {
        let mut session = Session::new(engine, &program)?;
        if let Err(error) = session.svm.add_program(PROGRAM_ID, &program) {
            writeln!(out, "rejected {}", one_line(&error.to_string()))?;
            return Ok(());
        }
        sessions.push(session);
    }
    writeln!(out, "loaded")?;

    for line in io::stdin().lock().lines() {
        let data = hex::decode(line?)?;
        for session in &mut sessions {
            let reply = session.run(data.clone())?;
            writeln!(out, "{} {reply}", session.engine.name())?;
        }
    }
    Ok(())
}
/// The LiteSVM configuration every program is loaded and deployed in.
fn test_validator() -> LiteSVM {
    let budget = ComputeBudget {
        compute_unit_limit: MAX_COMPUTE_UNITS,
        ..ComputeBudget::new_with_defaults(false)
    };
    LiteSVM::default()
        .with_mainnet_features()
        .with_builtins()
        .with_lamports(u64::MAX / 2)
        .with_sysvars()
        .with_feature_accounts()
        .with_compute_budget(budget)
        .with_sigverify(false)
        .with_blockhash_check(false)
        // Identical inputs must run again, not be refused as duplicate transactions.
        .with_transaction_history(0)
}

struct Session {
    engine: Engine,
    runs: Arc<Runs>,
    svm: LiteSVM,
    payer: Keypair,
}

impl Session {
    fn new(engine: Engine, program: &Arc<Vec<u8>>) -> Result<Self, Box<dyn Error>> {
        let mut svm = test_validator();
        let payer = Keypair::new();
        svm.airdrop(&payer.pubkey(), ACCOUNT_LAMPORTS)
            .map_err(|failure| failure.err)?;
        let runs = Arc::new(Runs::default());
        svm.set_invocation_inspect_callback(EngineSwitch {
            engine,
            program: Arc::clone(program),
            runs: Arc::clone(&runs),
        });
        Ok(Self {
            engine,
            runs,
            svm,
            payer,
        })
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

        let outcome = self.svm.simulate_transaction(transaction);
        self.runs.require_one(self.engine)?;
        match outcome {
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
            let status = if *code == 0 {
                CUSTOM_ZERO
            } else {
                u64::from(*code)
            };
            format!("code {cu} {status}")
        }
        _ if failure
            .meta
            .logs
            .contains(&format!("Program {PROGRAM_ID} failed: {ABORT_MESSAGE}")) =>
        {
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
