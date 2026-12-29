# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
#
# The part of launch.ps1 that StandardErrorClassifier.cs was made from.
#
# Nothing runs or imports this file, and it is not to be tidied. A test compares
# the two patterns in StandardErrorClassifier.cs with the two below, so a change
# on either side fails the build.
#
#   Source repository : SixFive7/Workspace657
#   File              : playwright/launch.ps1
#   Commit            : a9ac74738fe63ca8aee588489313b77574e2e504
#   Blob SHA-256      : 6a33e435dffa1c5439fb75f151ed5e02b24784a8cfb7beefd1cd91143c82e61d
#   Lines             : 1043-1050 of 1111
#
# Copy it from no other repository: the other copies of launch.ps1 lack its
# repairs, and warn at any line on standard error.
#
# To check it again: git -C <Workspace657> show a9ac747:playwright/launch.ps1 | sed -n '1043,1050p'
#
# ---- begin verbatim excerpt ----
        # Two groups on purpose. Prefix words (error:, fatal:) only count at the
        # start of a line, so prose like "no errors" does not trip them. Phrases
        # specific enough to be unambiguous match anywhere - notably the missing
        # browser build, which reports mid-sentence as
        # 'Browser "chromium" is not installed; expected executable at ...'.
        $StderrLooksLikeError =
          ($StderrText -match '(?im)^\s*(error\b|fatal\b|unknown option)') -or
          ($StderrText -match '(?i)(is not installed|cannot find|ENOENT|EACCES)')
