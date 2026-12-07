# Device Artwork & Perspective Design Standard

Every device in **Show All Batteries** must adhere to this locked-in visual and perspective standard so all hardware across Logitech, Apple, Razer, Keychron, and future brands looks cohesive on both Windows 11 Fluent Light and Fluent Dark themes.

## Perspective Standard (`DeviceArtworkPose`)
Every device icon resolves across three semantic states via `DeviceIconResolver` and `DeviceImageMultiConverter`:

1. **Dashboard — In Use / Connected (or Inactive)** (`DeviceArtworkPose.Standard` → `<device_key>.png`):
   - **Straight-on / top-down view** when the device is being used on the dashboard (and in the tray flyout / low-battery notice when not charging).
   - Rendered desaturated grayscale when Inactive.
2. **Dashboard — Charging (and Device Detail — Charging)** (`DeviceArtworkPose.Charging` → `<device_key>_charging.png`):
   - **Three-quarter (3/4) perspective** whenever the device is actively charging on the dashboard or inside its Device Detail view.
   - For earbuds with charging cases (e.g., AirPods Pro), this shows the closed charging case in 3/4 view.
3. **Device Detail View — Not Charging** (`DeviceArtworkPose.Detail` → optional `<device_key>_detail.png`, falling back to `<device_key>_charging.png`):
   - **Three-quarter (3/4) hero perspective** when navigating to a specific device's Detail view while it is not charging.
   - Devices whose non-charging 3/4 hero pose differs from their charging pose (such as AirPods Pro: open case + floating earbuds vs. closed charging case) supply a dedicated `<device_key>_detail.png`.
   - Devices that use the same 3/4 silhouette whether charging or in use (e.g., mice, keyboards, over-ear headphones) automatically fall back to `<device_key>_charging.png` (or Logi Options+ `side_*`).

## Visual Look & Feel Requirements
- **Studio photorealism only:** Always use photorealistic studio product photography or industrial 3D hardware renders consistent with Logitech MX Master and Apple AirPods Max artwork. Never ship flat, cartoony, or vector-illustrated device icons.
- **Canvas & format:** `512 × 512` 8-bit RGBA PNG with clean, anti-aliased transparent alpha (zero halo fringing or jagged edges).
- **Optical framing:** Center the subject with balanced visual weight (~`390–452 px` longest span inside `512 × 512`) so compact/blocky hardware (like an earbud charging case) matches the perceived scale of Logitech mice and AirPods Max on dashboard cards (`200 × 154`) and the detail hero stage (`230 × 188`).
- **Dual-theme tonal calibration:** Glossy white or silver hardware must retain sculptural shading and clear edge separation on **both** Fluent Dark (`#2B2F37`) and Fluent Light (`#FFFFFF`) card surfaces (soft highlight rolloff below clipped `#FFFFFF`, subtle sculptural midtone contrast, vibrant status LEDs preserved).
- **Side-by-side verification:** Always preview new device renders side-by-side next to Logitech MX Master and Apple AirPods Max on both Dark and Light card surfaces before shipping.
