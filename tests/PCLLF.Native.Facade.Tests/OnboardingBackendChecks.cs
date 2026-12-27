// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System.Globalization;
using PCL;

namespace PCLLF.Native.Facade.Tests;

internal static class OnboardingBackendChecks
{
    private const string StepKey = OnboardingBackend.OnboardingStepSetting;
    private const string TourKey = OnboardingBackend.OnboardingTourSetting;
    private const string RegistryPath = @"HKEY_CURRENT_USER\Software\PCL Living Fork";

    internal static void Run(FixtureEnvironment environment)
    {
        bool neuro = typeof(Settings).Assembly.GetType("PCL.NeuroMusicPage") != null;
        Native.Check(StepKey == (neuro ? "UiNeuroOnboardingStep" : "UiOnboardingStep") &&
            TourKey == (neuro ? "UiNeuroOnboardingTour" : "UiOnboardingTour"), "Wrong edition's onboarding storage.");
        string otherStep = neuro ? "UiOnboardingStep" : "UiNeuroOnboardingStep";
        string otherTour = neuro ? "UiOnboardingTour" : "UiNeuroOnboardingTour";
        var stepCache = Settings.Entries[StepKey].ValueCache;
        var tourCache = Settings.Entries[TourKey].ValueCache;
        stepCache.TryGetValue("", out var previousStep);
        tourCache.TryGetValue("", out var previousTour);

        object settings = Native.Field(typeof(Settings), "Backend").GetValue(null)!;
        object host = Native.Get(settings, "host")!;
        var read = (Func<string, string, string?, string?>)Native.Get(host, "ReadRegistry")!;
        var write = (Action<string, string, string?>)Native.Get(host, "WriteRegistry")!;
        var registry = new Dictionary<(string Path, string Key), string?>();
        registry[(RegistryPath, otherStep)] = "6";
        registry[(RegistryPath, otherTour)] = "3";
        bool failTourWrite = false;

        try
        {
            // Stub the onboarding registry values at the platform boundary, keeping the
            // real settings engine, schema and the fixture's other guards.
            Native.Set(host, "ReadRegistry", new Func<string, string, string?, string?>((path, key, fallback) =>
                key is StepKey or TourKey || key == otherStep || key == otherTour
                    ? registry.GetValueOrDefault((path, key), fallback) : read(path, key, fallback)));
            Native.Set(host, "WriteRegistry", new Action<string, string, string?>((path, key, value) =>
            {
                if (key is StepKey or TourKey || key == otherStep || key == otherTour)
                {
                    if (key == TourKey && failTourWrite)
                        throw new IOException("Synthetic onboarding registry write failure.");
                    registry[(path, key)] = value;
                }
                else
                    write(path, key, value);
            }));

            ClearProgressCache();
            IOnboardingBackend backend = new OnboardingBackend();
            Native.Check(backend.ReadProgress() == new OnboardingProgress(OnboardingStep.NotOffered),
                "An empty registry must start the guide at NotOffered.");

            foreach (OnboardingStep step in Enum.GetValues<OnboardingStep>())
            {
                var progress = new OnboardingProgress(step, (int)step + 1);
                backend.SaveProgress(progress);
                VerifySavedProgress(progress);
            }

            var retry = new OnboardingProgress(OnboardingStep.Tour, 3);
            failTourWrite = true;
            backend.SaveProgress(retry);
            failTourWrite = false;
            backend.SaveProgress(retry);
            VerifySavedProgress(retry);

            foreach (string invalid in new[] { StoredInteger(-1), StoredInteger(int.MaxValue), "invalid" })
            {
                registry[(RegistryPath, StepKey)] = invalid;
                ClearProgressCache();
                Native.Check(backend.ReadProgress().Step == OnboardingStep.NotOffered,
                    $"An invalid stored onboarding step ({invalid}) must fall back to NotOffered.");
            }
            Native.Check(registry[(RegistryPath, otherStep)] == "6" && registry[(RegistryPath, otherTour)] == "3",
                "Saving onboarding progress modified the other edition.");
        }
        finally
        {
            Native.Set(host, "ReadRegistry", read);
            Native.Set(host, "WriteRegistry", write);
            ClearProgressCache();
            if (previousStep is not null)
                stepCache[""] = previousStep;
            if (previousTour is not null)
                tourCache[""] = previousTour;
        }

        void ClearProgressCache()
        {
            stepCache.TryRemove("", out _);
            tourCache.TryRemove("", out _);
        }

        void VerifySavedProgress(OnboardingProgress progress)
        {
            Native.Check(registry.GetValueOrDefault((RegistryPath, StepKey)) == StoredInteger((int)progress.Step) &&
                         registry.GetValueOrDefault((RegistryPath, TourKey)) == StoredInteger(progress.TourIndex),
                $"Progress for {progress.Step} must be written to the LF registry before SaveProgress returns.");
            ClearProgressCache();
            Native.Check(new OnboardingBackend().ReadProgress() == progress,
                $"Progress for {progress.Step} must round-trip after the settings cache is cleared.");
        }
    }

    private static string StoredInteger(int value) => value.ToString(CultureInfo.CurrentCulture);
}
