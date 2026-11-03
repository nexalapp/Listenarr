/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2026 Listenarr Contributors
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Affero General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU Affero General Public License for more details.
 *
 * You should have received a copy of the GNU Affero General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */
namespace Listenarr.Application.Audiobooks.AutoGrab
{
    /// <summary>
    /// A standing request for auto-grab to run at its next tick rather than wait out
    /// its hour.
    ///
    /// Ticking a list is a person saying "this one too", and an hour of nothing in
    /// reply reads as a broken switch - it did, repeatedly, before the tasks page
    /// existed to show what was being waited on. Changing what is followed therefore
    /// asks for a run; the interval governs the unattended case, which is what it was
    /// for.
    /// </summary>
    public interface IAutoGrabTrigger
    {
        /// <summary>Asks for a run at the next tick.</summary>
        void RunNow();

        /// <summary>Takes the request, if one is outstanding.</summary>
        bool Consume();
    }

    public sealed class AutoGrabTrigger : IAutoGrabTrigger
    {
        private int _requested;

        public void RunNow() => Interlocked.Exchange(ref _requested, 1);

        public bool Consume() => Interlocked.Exchange(ref _requested, 0) == 1;
    }
}
