# Toward Cognitive Gamma Entrainment in VR: Beyond Central Visual Flicker with Multisensory Stimulation

**Ayoung Shin**, **Haechan Lee**, **Uijong Ju**  
Department of Information Display, Kyung Hee University

## Overview

This repository contains the core Unity C# stimulation script from our paper, *Toward Cognitive Gamma Entrainment in VR: Beyond Central Visual Flicker with Multisensory Stimulation*. It provides synchronized control of 40-Hz visual, auditory, and haptic stimulation in VR, with optional central masking for peripheral visual presentation.

## Contents

- [`Multimodal40HzStimulator.cs`](./Multimodal40HzStimulator.cs) — Core Unity `MonoBehaviour` script implementing:
  - **Visual:** Frame-locked 40-Hz luminance alternation via `MaterialPropertyBlock` at an 80-Hz XR refresh rate, App SpaceWarp disabling, and optional central mask toggling (`enablePeripheralMask`).
  - **Auditory:** Real-time 1-kHz sinusoidal carrier amplitude-gated at 40 Hz (50% duty cycle) on Unity's audio DSP clock.
  - **Haptic:** Serial command interface for an external microcontroller (pre-block calibration and trial-level start/stop control).
  - **Sync & Logging:** Trial-level EEG marker injection hooks and timestamped Unity/serial CSV logging.

## Requirements

- **Unity** with `.NET Framework` API compatibility (`System.IO.Ports`)
- **Meta XR SDK** (80-Hz display control / `OVRManager`)
- External EEG marker component (`SimpleExample` exposing `InjectStimOn` / `InjectStimOff`); runtime marker injection and haptic serial I/O can be toggled in the Inspector.

> **Note:** Only the core stimulation control script is provided as a reference implementation. External microcontroller firmware, EEG SDK wrappers, task scenes, and analysis scripts are not included.

## Citation

Publication details and BibTeX will be added upon publication.
