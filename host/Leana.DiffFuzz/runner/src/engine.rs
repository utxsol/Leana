//! Chooses which of solana-sbpf's two engines runs the program, and records which one did.
//!
//! LiteSVM compiles every program it loads, and Agave prefers compiled code. Its only other path is
//! the interpreter, which it takes for a program that is loaded and verified but not compiled. So
//! for the interpreter, the program is swapped for such a copy just before each transaction. The
//! file, input, syscalls, features and compute budget stay the same.

use {
    crate::PROGRAM_ID,
    litesvm::{InvocationInspectCallback, LiteSVM},
    solana_program_runtime::{
        invoke_context::InvokeContext,
        program_cache_entry::{ProgramCacheEntry, ProgramCacheEntryType},
        solana_sbpf::{elf::Executable, verifier::RequisiteVerifier},
    },
    solana_transaction::sanitized::SanitizedTransaction,
    solana_transaction_context::IndexOfAccount,
    std::{
        error::Error,
        sync::{
            Arc,
            atomic::{AtomicU64, Ordering},
        },
    },
};

#[derive(Clone, Copy, PartialEq, Eq)]
pub enum Engine {
    Interpreter,
    Jit,
}

impl Engine {
    pub const ALL: [Self; 2] = [Self::Interpreter, Self::Jit];

    pub fn name(self) -> &'static str {
        match self {
            Self::Interpreter => "interpreter",
            Self::Jit => "jit",
        }
    }
}

/// How often Agave itself says each engine ran the program.
#[derive(Default)]
pub struct Runs {
    interpreter: AtomicU64,
    jit: AtomicU64,
}

impl Runs {
    /// Fails unless this engine ran exactly once, and the other never, since the last call.
    pub fn require_one(&self, engine: Engine) -> Result<(), String> {
        let interpreted = self.interpreter.swap(0, Ordering::Relaxed);
        let compiled = self.jit.swap(0, Ordering::Relaxed);
        let expected = match engine {
            Engine::Interpreter => (1, 0),
            Engine::Jit => (0, 1),
        };
        if (interpreted, compiled) == expected {
            Ok(())
        } else {
            Err(format!(
                "wanted one run by the {} engine, but the interpreter ran {interpreted} times and the JIT {compiled} times",
                engine.name()
            ))
        }
    }
}

pub struct EngineSwitch {
    pub engine: Engine,
    pub program: Arc<Vec<u8>>,
    pub runs: Arc<Runs>,
}

impl EngineSwitch {
    /// A copy of the cached program without machine code, and with counters of its own.
    fn prepared(&self, cached: &ProgramCacheEntry) -> Result<ProgramCacheEntry, Box<dyn Error>> {
        let ProgramCacheEntryType::Loaded(executable) = &cached.program else {
            return Err("the program is not loaded".into());
        };
        let copy = Executable::load(&self.program, executable.get_loader().clone())?;
        copy.verify::<RequisiteVerifier>()?;
        if self.engine == Engine::Jit {
            copy.jit_compile()?;
        }
        Ok(ProgramCacheEntry {
            program: ProgramCacheEntryType::Loaded(copy),
            account_owner: cached.account_owner,
            deployment_slot: cached.deployment_slot,
            ..ProgramCacheEntry::default()
        })
    }
}

impl InvocationInspectCallback for EngineSwitch {
    /// If the copy cannot be made, the compiled program runs, which `require_one` notices.
    fn before_invocation(
        &self,
        _: &LiteSVM,
        _: &SanitizedTransaction,
        _: &[IndexOfAccount],
        context: &mut InvokeContext,
        _: bool,
    ) {
        let cache = &mut context.program_cache_for_tx_batch;
        if let Some(entry) = cache
            .find(&PROGRAM_ID)
            .and_then(|cached| self.prepared(&cached).ok())
        {
            cache.replenish(PROGRAM_ID, Arc::new(entry));
        }
    }

    fn after_invocation(
        &self,
        _: &LiteSVM,
        _: &SanitizedTransaction,
        _: &[IndexOfAccount],
        context: &InvokeContext,
        _: bool,
    ) {
        if let Some(entry) = context.program_cache_for_tx_batch.find(&PROGRAM_ID) {
            let stats = &entry.stats;
            let count = |from: &AtomicU64, to: &AtomicU64| {
                to.fetch_add(from.load(Ordering::Relaxed), Ordering::Relaxed);
            };
            count(&stats.interpreted_invocations, &self.runs.interpreter);
            count(&stats.jit_invocations, &self.runs.jit);
        }
    }
}
