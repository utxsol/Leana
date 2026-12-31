module Smoke
#lang-pulse
open Pulse.Lib.Pervasives
module U32 = FStar.UInt32

fn swap (x y: ref U32.t) (#a #b: erased U32.t)
  requires x |-> a ** y |-> b
  ensures x |-> b ** y |-> a
{
  let old = !x;
  x := !y;
  y := old;
}
