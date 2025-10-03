using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;
using MudBlazor;
using System.Linq;
using System.Linq.Expressions;

namespace MidiJukebox.Classes
{
    public static class Extensions
    {
        public static string ToDurationString(this TimeSpan timeSpan)
            => timeSpan.ToString(timeSpan.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");

        /// <summary>
        /// Returns a new MidiFile where events on specified channels are delayed by the given milliseconds.
        /// channelDelays keys are MIDI channels 0..15 (channel 1 in most UIs = 0 here).
        /// </summary>
        public static MidiFile ApplyChannelDelays(this MidiFile midiFile, Dictionary<int, int> channelDelays)
        {
            ArgumentNullException.ThrowIfNull(midiFile);
            ArgumentNullException.ThrowIfNull(channelDelays);
            if (channelDelays.Count == 0 || channelDelays.Values.All(v => v == 0)) return midiFile.Clone();

            // Work on a clone so original isn't mutated
            var result = midiFile.Clone();
            var tempoMap = result.GetTempoMap();

            foreach (var trackChunk in result.GetTrackChunks())
            {
                var originalEvents = trackChunk.Events.ToArray();

                var timedList = new List<(TimedEvent timedEvent, int originalIndex)>();
                long absTime = 0;
                long originalEndOfTrackTime = -1;

                // Build absolute-times list; ignore EndOfTrackEvent if present (writer will add it)
                for (int i = 0; i < originalEvents.Length; i++)
                {
                    var ev = originalEvents[i];
                    absTime += ev.DeltaTime;

                    if (ev is EndOfTrackEvent)
                    {
                        // record original EOT absolute time so we can preserve trailing silence
                        originalEndOfTrackTime = absTime;
                        continue;
                    }

                    timedList.Add((new TimedEvent(ev, absTime), i));
                }

                // Apply per-channel delays (convert ms -> ticks at the event time so tempo changes are respected)
                for (int i = 0; i < timedList.Count; i++)
                {
                    var te = timedList[i].timedEvent;
                    if (te.Event is ChannelEvent channelEvent)
                    {
                        if (channelDelays.TryGetValue((int)channelEvent.Channel, out var delayMs) && delayMs != 0)
                        {
                            // Convert delay in milliseconds into ticks at this event's time
                            var metricDelay = new MetricTimeSpan(0, 0, 0, Math.Abs(delayMs));
                            long delayTicks = LengthConverter.ConvertFrom(metricDelay, te.Time, tempoMap);

                            // If delayMs is negative (advance), subtract; otherwise add
                            te.Time = delayMs < 0 ? Math.Max(0, te.Time - delayTicks) : te.Time + delayTicks;
                        }
                    }
                }

                // Sort by new absolute time (stable by original index)
                var orderedTimed = timedList
                    .OrderBy(t => t.timedEvent.Time)
                    .ThenBy(t => t.originalIndex)
                    .Select(t => t.timedEvent)
                    .ToList();

                // Rebuild events (set correct delta-times). Do NOT add EndOfTrackEvent manually.
                trackChunk.Events.Clear();
                long prevTime = 0;
                foreach (var te in orderedTimed)
                {
                    var ev = te.Event;
                    ev.DeltaTime = te.Time - prevTime; // delta-time is relative to previous event.
                    trackChunk.Events.Add(ev);
                    prevTime = te.Time;
                }

                // Preserve original end-of-track time (if it was after last event)
                long finalEotTime = Math.Max(prevTime, originalEndOfTrackTime > 0 ? originalEndOfTrackTime : prevTime);
                long extraTrailing = finalEotTime - prevTime;

                if (extraTrailing > 0)
                {
                    if (trackChunk.Events.Count > 0)
                    {
                        // Extend the last event's delta so writer will write EOT after the desired delay.
                        var last = trackChunk.Events.Last();
                        checked { last.DeltaTime += extraTrailing; } // should not overflow in reasonable files
                    }
                    else
                    {
                        // Track has no events but original had trailing silence — insert a harmless meta event
                        // with the required delta so EOT gets placed at the original time.
                        var filler = new SequenceTrackNameEvent(string.Empty) { DeltaTime = extraTrailing };
                        trackChunk.Events.Add(filler);
                    }
                }
                // Do not add EndOfTrackEvent: DryWetMIDI writes it automatically on write. (Adding one will throw.)
            }

            return result;
        }

        public static IQueryable<T> ApplyMudFilters<T>(this IQueryable<T> query, IEnumerable<IFilterDefinition<T>>? filters)
        {
            foreach (var filter in filters ?? [])
            {
                var expr = FilterExpressionGenerator.GenerateExpression(filter,
                            new FilterOptions { FilterCaseSensitivity = DataGridFilterCaseSensitivity.Ignore });
                query = query.Where(expr);
            }

            return query;
        }

        public static IQueryable<T> ApplyMudSorts<T>(this IQueryable<T> query, IEnumerable<SortDefinition<T>>? sortDefs)
        {
            if (sortDefs == null || !sortDefs.Any())
                return query;

            IOrderedQueryable<T>? ordered = null;

            foreach (var def in sortDefs)
            {
                if (!string.IsNullOrWhiteSpace(def.SortBy))
                {
                    var param = Expression.Parameter(typeof(T), "x");
                    var body = Expression.PropertyOrField(param, def.SortBy);
                    var converted = Expression.Convert(body, typeof(object));
                    var lambda = Expression.Lambda<Func<T, object?>>(converted, param);

                    if (ordered == null)
                    {
                        ordered = def.Descending
                            ? query.OrderByDescending(lambda)
                            : query.OrderBy(lambda);
                    }
                    else
                    {
                        ordered = def.Descending
                            ? ordered.ThenByDescending(lambda)
                            : ordered.ThenBy(lambda);
                    }
                }
            }

            return ordered ?? query;
        }
    }
}