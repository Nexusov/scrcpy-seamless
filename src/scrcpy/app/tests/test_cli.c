#include "common.h"

#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <stdint.h>
#include <string.h>
#include <unistd.h>

#include "cli.h"
#include "options.h"

#include "../../../../tests/fixtures/options/native-cli-inventory-baseline.inc"

static void test_flag_version(void) {
    struct scrcpy_cli_args args = {
        .opts = scrcpy_options_default,
        .help = false,
        .version = false,
    };

    char *argv[] = {"scrcpy", "-v"};

    bool ok = scrcpy_parse_args(&args, 2, argv);
    assert(ok);
    assert(!args.help);
    assert(args.version);
}

static void test_flag_help(void) {
    struct scrcpy_cli_args args = {
        .opts = scrcpy_options_default,
        .help = false,
        .version = false,
    };

    char *argv[] = {"scrcpy", "--help"};

    bool ok = scrcpy_parse_args(&args, 2, argv);
    assert(ok);
    assert(args.help);
    assert(!args.version);
}

// Check the option declarations compiled into the native parser.
static void test_generated_option_table(void) {
    enum {
        EXPECTED_OPTIONS = 120,
        EXPECTED_LONG_OPTIONS = 117,
        EXPECTED_SHORT_OPTIONS = 20,
        EXPECTED_OPTIONAL_ARGUMENTS = 3,
    };

    assert(sc_cli_option_count() == EXPECTED_OPTIONS);
    assert(sc_cli_option_count() == ARRAY_LEN(phase3_cli_inventory) + 11);

    static const char *const internal_options[] = {
        "seamless-machine", "seamless-session-id",
        "seamless-parent-pid", "seamless-parent-created",
        "seamless-connection-plan",
    };

    size_t long_count = 0;
    size_t short_count = 0;
    size_t optional_count = 0;
    size_t baseline_index = 0;
    size_t internal_index = 0;
    unsigned shortcut_count = 0;
    unsigned clipboard_option_count = 0;
    unsigned upstream_option_count = 0;
    for (size_t index = 0; index < sc_cli_option_count(); ++index) {
        struct sc_cli_option_test_info option;
        assert(sc_cli_option_get_test_info(index, &option));
        if (option.longopt && !strcmp(option.longopt, "shortcut-bindings")) {
            assert(option.has_arg && !option.optional_arg && !option.shortopt && option.documented);
            ++shortcut_count;
        } else if (option.longopt && !strcmp(option.longopt, "clipboard-sync-on-copy")) {
            assert(!option.has_arg && !option.optional_arg && !option.shortopt && option.documented);
            ++clipboard_option_count;
        } else if (option.longopt && (!strcmp(option.longopt, "hwdec")
                   || !strcmp(option.longopt, "vd-name")
                   || !strcmp(option.longopt, "ignore-video-encoder-constraints")
                   || !strcmp(option.longopt, "no-terminal-title"))) {
            assert(option.has_arg == (!strcmp(option.longopt, "hwdec")
                                      || !strcmp(option.longopt, "vd-name")));
            assert(!option.optional_arg && !option.shortopt && option.documented);
            ++upstream_option_count;
        } else if (baseline_index < ARRAY_LEN(phase3_cli_inventory)) {
            const struct sc_cli_option_test_info *baseline =
                &phase3_cli_inventory[baseline_index++];
            assert(!!option.longopt == !!baseline->longopt);
            if (baseline->longopt) {
                assert(!strcmp(option.longopt, baseline->longopt));
            }
            assert(option.shortopt == baseline->shortopt);
            assert(option.has_arg == baseline->has_arg);
            assert(option.optional_arg == baseline->optional_arg);
            assert(option.documented == baseline->documented);
            assert(option.documented);
        } else {
            assert(!strcmp(option.longopt, internal_options[internal_index]));
            assert(!option.shortopt);
            assert(option.has_arg == (internal_index != 0));
            assert(!option.optional_arg);
            assert(!option.documented);
            ++internal_index;
        }
        assert(option.longopt || option.shortopt);
        assert(!option.optional_arg || option.has_arg);
        long_count += !!option.longopt;
        short_count += !!option.shortopt;
        optional_count += option.optional_arg;

        if (index == 0) {
            assert(!strcmp(option.longopt, "always-on-top"));
        }
        if (option.longopt && !strcmp(option.longopt, "flex-display")) {
            assert(!strcmp(option.longopt, "flex-display"));
            assert(option.shortopt == 'x');
        }
    }

    assert(shortcut_count == 1);
    assert(upstream_option_count == 4);
    assert(clipboard_option_count == 1);
    assert(baseline_index == ARRAY_LEN(phase3_cli_inventory));
    assert(internal_index == ARRAY_LEN(internal_options));
    assert(long_count == EXPECTED_LONG_OPTIONS);
    assert(short_count == EXPECTED_SHORT_OPTIONS);
    assert(optional_count == EXPECTED_OPTIONAL_ARGUMENTS);

    struct sc_cli_option_test_info out_of_range;
    assert(!sc_cli_option_get_test_info(sc_cli_option_count(), &out_of_range));
}

// Check representative long, short and context-sensitive short-only aliases.
static void test_generated_option_parser(void) {
    struct scrcpy_cli_args args = {
        .opts = scrcpy_options_default,
    };

    char *argv[] = {
        "scrcpy", "--always-on-top", "-b", "5M", "-G", "-K", "-M",
    };
    assert(scrcpy_parse_args(&args, ARRAY_LEN(argv), argv));
    assert(args.opts.always_on_top);
    assert(args.opts.video_bit_rate == 5000000);
    assert(args.opts.gamepad_input_mode == SC_GAMEPAD_INPUT_MODE_UHID);
    assert(args.opts.keyboard_input_mode == SC_KEYBOARD_INPUT_MODE_UHID);
    assert(args.opts.mouse_input_mode == SC_MOUSE_INPUT_MODE_UHID);
}

// Check all three optional-argument declarations through getopt.
static void test_generated_optional_arguments(void) {
    struct scrcpy_cli_args args = {
        .opts = scrcpy_options_default,
    };
    char *argv[] = {
        "scrcpy", "--new-display", "--pause-on-exit", "--tcpip",
    };
    assert(scrcpy_parse_args(&args, ARRAY_LEN(argv), argv));
    assert(args.opts.new_display);
    assert(!strcmp(args.opts.new_display, ""));
    assert(args.pause_on_exit == SC_PAUSE_ON_EXIT_TRUE);
    assert(args.opts.tcpip);
    assert(!args.opts.tcpip_dst);

    struct scrcpy_cli_args with_values = {
        .opts = scrcpy_options_default,
    };
    char *values[] = {
        "scrcpy", "--new-display=1920x1080/420", "--pause-on-exit=if-error",
        "--tcpip=192.0.2.10:5555",
    };
    assert(scrcpy_parse_args(&with_values, ARRAY_LEN(values), values));
    assert(!strcmp(with_values.opts.new_display, "1920x1080/420"));
    assert(with_values.pause_on_exit == SC_PAUSE_ON_EXIT_IF_ERROR);
    assert(!strcmp(with_values.opts.tcpip_dst, "192.0.2.10:5555"));
}

static void
exclude_added_option_help(char *help, const char *header) {
    char *start = strstr(help, header);
    assert(start && start > help && start[-1] == '\n');
    char *next = strstr(start, "\n    -");
    assert(next);
    ++next;
    memmove(start, next, strlen(next) + 1);
}

// Check that the generated declarations still produce native help output.
static void test_generated_option_help(void) {
    FILE *help_file = tmpfile();
    assert(help_file);

    fflush(stdout);
    int saved_stdout = dup(fileno(stdout));
    assert(saved_stdout >= 0);
    assert(dup2(fileno(help_file), fileno(stdout)) >= 0);
    scrcpy_print_usage("scrcpy");
    fflush(stdout);
    assert(dup2(saved_stdout, fileno(stdout)) >= 0);
    close(saved_stdout);

    assert(fseek(help_file, 0, SEEK_END) == 0);
    long help_size = ftell(help_file);
    assert(help_size > 0);
    rewind(help_file);

    char *help = malloc((size_t) help_size + 1);
    assert(help);
    assert(fread(help, 1, (size_t) help_size, help_file) == (size_t) help_size);
    help[help_size] = '\0';
    assert(strstr(help, "Usage: scrcpy [options]"));
    assert(strstr(help, "-h, --help"));
    assert(strstr(help, "--new-display"));
    assert(strstr(help, "--port=port[:port]"));
    assert(strstr(help, "-G"));

    // Remove only the separately asserted new option; retain the entire legacy help fingerprint.
    char *shortcut_start = strstr(help, "    --shortcut-bindings=json");
    assert(shortcut_start);
    char *shortcut_end = strstr(shortcut_start, "    --shortcut-mod=");
    assert(shortcut_end && shortcut_end > shortcut_start);
    char *description = strstr(shortcut_start, "Override focused mirror keyboard actions");
    assert(description && description < shortcut_end);
    char *global_note = strstr(shortcut_start, "global shortcuts.");
    assert(global_note && global_note < shortcut_end);
    memmove(shortcut_start, shortcut_end, strlen(shortcut_end) + 1);

    exclude_added_option_help(help, "    --vd-name=name");
    exclude_added_option_help(help, "    --hwdec=mode");
    exclude_added_option_help(help, "    --ignore-video-encoder-constraints");
    exclude_added_option_help(help, "    --no-terminal-title");
    exclude_added_option_help(help, "    --clipboard-sync-on-copy");

    const char old_codec_help[] = "Select a video codec (h264, h265 or av1).";
    const char new_codec_help[] = "Select a video codec (h264, h265, av1, vp8 or vp9).";
    char *codec_help = strstr(help, new_codec_help);
    assert(codec_help);
    char *after_codecs = codec_help + sizeof(new_codec_help) - 1;
    memmove(codec_help + sizeof(old_codec_help) - 1, after_codecs, strlen(after_codecs) + 1);
    memcpy(codec_help, old_codec_help, sizeof(old_codec_help) - 1);

    // Verify the visible modifier before comparing with the original help.
    assert(!strstr(help, "MOD+"));
    char *legend = strstr(help, "ALT is the shortcut modifier");
    assert(legend);
    memcpy(legend, "MOD", 3);
    for (char *key = strstr(help, "ALT+"); key; key = strstr(key + 4, "ALT+")) {
        memcpy(key, "MOD", 3);
    }

    // Frozen rendered --help fingerprint from the unchanged Phase 3 CLI.
    const uint64_t phase3_help_fnv1a64 = UINT64_C(0x8da481d232d1d42d);
    const uint64_t fnv_offset_basis = UINT64_C(0xcbf29ce484222325);
    const uint64_t fnv_prime = UINT64_C(0x100000001b3);
    uint64_t help_hash = fnv_offset_basis;
    for (const unsigned char *cursor = (const unsigned char *) help;
         *cursor; ++cursor) {
        if (*cursor != '\r') {
            help_hash = (help_hash ^ *cursor) * fnv_prime;
        }
    }
    assert(help_hash == phase3_help_fnv1a64);

    free(help);
    fclose(help_file);
}

static void test_options(void) {
    struct scrcpy_cli_args args = {
        .opts = scrcpy_options_default,
        .help = false,
        .version = false,
    };

    char *argv[] = {
        "scrcpy",
        "--always-on-top",
        "--video-bit-rate", "5M",
        "--crop", "100:200:300:400",
        "--fullscreen",
        "--max-fps", "30",
        "--max-size", "1024",
        // "--no-control" is not compatible with "--turn-screen-off"
        // "--no-playback" is not compatible with "--fulscreen"
        "--port", "1234:1236",
        "--push-target", "/sdcard/Movies",
        "--record", "file",
        "--record-format", "mkv",
        "--serial", "0123456789abcdef",
        "--show-touches",
        "--turn-screen-off",
        "--prefer-text",
        "--window-title", "my device",
        "--window-x", "100",
        "--window-y", "-1",
        "--window-width", "600",
        "--window-height", "0",
        "--window-borderless",
    };

    bool ok = scrcpy_parse_args(&args, ARRAY_LEN(argv), argv);
    assert(ok);

    const struct scrcpy_options *opts = &args.opts;
    assert(opts->always_on_top);
    assert(opts->video_bit_rate == 5000000);
    assert(!strcmp(opts->crop, "100:200:300:400"));
    assert(opts->fullscreen);
    assert(!strcmp(opts->max_fps, "30"));
    assert(opts->max_size == 1024);
    assert(opts->port_range.first == 1234);
    assert(opts->port_range.last == 1236);
    assert(!strcmp(opts->push_target, "/sdcard/Movies"));
    assert(!strcmp(opts->record_filename, "file"));
    assert(opts->record_format == SC_RECORD_FORMAT_MKV);
    assert(!strcmp(opts->serial, "0123456789abcdef"));
    assert(opts->show_touches);
    assert(opts->turn_screen_off);
    assert(opts->key_inject_mode == SC_KEY_INJECT_MODE_TEXT);
    assert(!strcmp(opts->window_title, "my device"));
    assert(opts->window_x == 100);
    assert(opts->window_y == -1);
    assert(opts->window_width == 600);
    assert(opts->window_height == 0);
    assert(opts->window_borderless);
}

static void test_options2(void) {
    struct scrcpy_cli_args args = {
        .opts = scrcpy_options_default,
        .help = false,
        .version = false,
    };

    char *argv[] = {
        "scrcpy",
        "--no-control",
        "--no-playback",
        "--record", "file.mp4", // cannot enable --no-playback without recording
    };

    bool ok = scrcpy_parse_args(&args, ARRAY_LEN(argv), argv);
    assert(ok);

    const struct scrcpy_options *opts = &args.opts;
    assert(!opts->control);
    assert(!opts->video_playback);
    assert(!opts->audio_playback);
    assert(!strcmp(opts->record_filename, "file.mp4"));
    assert(opts->record_format == SC_RECORD_FORMAT_MP4);
}

// Check that flex display conflicts with effective, nonzero window dimensions.
static void test_flex_display_window_dimensions(void) {
    struct {
        int argc;
        char *argv[7];
        bool accepted;
        uint16_t width;
        uint16_t height;
    } cases[] = {
        {3, {"scrcpy", "--new-display", "--flex-display"}, true, 0, 0},
        {5, {"scrcpy", "--new-display", "--flex-display",
             "--window-width", "0"}, true, 0, 0},
        {5, {"scrcpy", "--new-display", "--flex-display",
             "--window-height", "0"}, true, 0, 0},
        {7, {"scrcpy", "--new-display", "--flex-display",
             "--window-width", "0", "--window-height", "0"},
             true, 0, 0},
        {5, {"scrcpy", "--new-display", "--flex-display",
             "--window-width", "1"}, false, 0, 0},
        {5, {"scrcpy", "--new-display", "--flex-display",
             "--window-height", "1"}, false, 0, 0},
    };

    for (size_t index = 0; index < ARRAY_LEN(cases); ++index) {
        struct scrcpy_cli_args args = {
            .opts = scrcpy_options_default,
        };
        bool accepted = scrcpy_parse_args(&args, cases[index].argc,
                                          cases[index].argv);
        assert(accepted == cases[index].accepted);

        if (accepted) {
            assert(args.opts.new_display);
            assert(args.opts.flex_display);
            assert(args.opts.window_width == cases[index].width);
            assert(args.opts.window_height == cases[index].height);
        }
    }
}

// Parse one numeric option through the native CLI and its final validation.
static bool parse_numeric_option(char *option, char *value,
                                 struct scrcpy_cli_args *args) {
    char *argv[] = {"scrcpy", option, value};
    return scrcpy_parse_args(args, ARRAY_LEN(argv), argv);
}

// Check effective time limits independently of managed reconnect preflight.
static void test_time_limit_numeric_values(void) {
    struct scrcpy_cli_args defaults = {
        .opts = scrcpy_options_default,
    };
    char *default_argv[] = {"scrcpy"};
    assert(scrcpy_parse_args(&defaults, ARRAY_LEN(default_argv), default_argv));
    assert(!defaults.opts.time_limit);

    struct {
        char *value;
        bool accepted;
        unsigned seconds;
    } cases[] = {
        {"0", true, 0},
        {"00", true, 0},
        {"0x0", true, 0},
        {"0X0", true, 0},
        {"+0", true, 0},
        {"-0", true, 0},
        {"1", true, 1},
        {"010", true, 8},
        {"0x10", true, 16},
        {"2147483647", true, INT32_MAX},
        {"", false, 0},
        {"08", false, 0},
        {"0x", false, 0},
        {"0.0", false, 0},
        {"-1", false, 0},
        {"2147483648", false, 0},
        {"999999999999999999999999", false, 0},
        {"+", false, 0},
        {"-", false, 0},
        // Native strtol accepts leading whitespace; Core deliberately does not.
        {" 0", true, 0},
        {"\t+0", true, 0},
        {"0 ", false, 0},
        {" ", false, 0},
    };

    for (size_t index = 0; index < ARRAY_LEN(cases); ++index) {
        struct scrcpy_cli_args args = {
            .opts = scrcpy_options_default,
        };
        bool accepted = parse_numeric_option("--time-limit", cases[index].value,
                                             &args);
        assert(accepted == cases[index].accepted);

        if (accepted) {
            assert(args.opts.time_limit == SC_TICK_FROM_SEC(cases[index].seconds));
        }
    }
}

// Characterize the actual native port grammar and effective sorted endpoints.
static void test_port_range_components(void) {
    struct {
        char *value;
        bool accepted;
        uint16_t first;
        uint16_t last;
    } cases[] = {
        {"27183", true, 27183, 27183},
        {"27183:27199", true, 27183, 27199},
        {"27199:27183", true, 27183, 27199},
        {"0", true, 0, 0},
        {"0:65535", true, 0, 65535},
        {"010:0x10", true, 8, 16},
        {"+0X10:-0", true, 0, 16},
        {"08", false, 0, 0},
        {"0x", false, 0, 0},
        {"-1", false, 0, 0},
        {"65536", false, 0, 0},
        {":27183", false, 0, 0},
        {"27183:", false, 0, 0},
        {"1:2:3", false, 0, 0},
        {"1junk", false, 0, 0},
        {"+", false, 0, 0},
        {"", false, 0, 0},
    };

    for (size_t index = 0; index < ARRAY_LEN(cases); ++index) {
        struct scrcpy_cli_args args = {
            .opts = scrcpy_options_default,
        };
        bool accepted = parse_numeric_option("--port", cases[index].value,
                                             &args);
        assert(accepted == cases[index].accepted);

        if (accepted) {
            assert(args.opts.port_range.first == cases[index].first);
            assert(args.opts.port_range.last == cases[index].last);
        }
    }
}

// Check the native audio output buffer boundaries and numeric spelling.
static void test_audio_output_buffer_boundaries(void) {
    struct {
        char *value;
        bool accepted;
        unsigned milliseconds;
    } cases[] = {
        {"0", true, 0},
        {"010", true, 8},
        {"08", false, 0},
        {"0x10", true, 16},
        {"1000", true, 1000},
        {"-1", false, 0},
        {"1001", false, 0},
        {"invalid", false, 0},
    };

    for (size_t index = 0; index < ARRAY_LEN(cases); ++index) {
        struct scrcpy_cli_args args = {
            .opts = scrcpy_options_default,
        };
        bool accepted = parse_numeric_option("--audio-output-buffer",
                                             cases[index].value, &args);
        assert(accepted == cases[index].accepted);

        if (accepted) {
            assert(args.opts.audio_output_buffer
                   == SC_TICK_FROM_MS(cases[index].milliseconds));
        }
    }
}

// Check the native maximum size boundaries and base-zero numeric spelling.
static void test_max_size_boundaries(void) {
    struct {
        char *value;
        bool accepted;
        uint16_t size;
    } cases[] = {
        {"0", true, 0},
        {"00", true, 0},
        {"010", true, 8},
        {"08", false, 0},
        {"0x10", true, 16},
        {"0X10", true, 16},
        {"+010", true, 8},
        {"-0", true, 0},
        {"65535", true, 65535},
        {"-1", false, 0},
        {"65536", false, 0},
        {"0x", false, 0},
        {"0xG", false, 0},
        {"10x", false, 0},
        {"999999999999999999999999", false, 0},
        {"invalid", false, 0},
    };

    for (size_t index = 0; index < ARRAY_LEN(cases); ++index) {
        struct scrcpy_cli_args args = {
            .opts = scrcpy_options_default,
        };
        bool accepted = parse_numeric_option("--max-size",
                                             cases[index].value, &args);
        assert(accepted == cases[index].accepted);

        if (accepted) {
            assert(args.opts.max_size == cases[index].size);
        }
    }
}

// Check the native power-of-two alignment domain and numeric spelling.
static void test_min_size_alignment_values(void) {
    struct {
        char *value;
        bool accepted;
        uint8_t alignment;
    } cases[] = {
        {"1", true, 1},
        {"2", true, 2},
        {"4", true, 4},
        {"8", true, 8},
        {"010", true, 8},
        {"+010", true, 8},
        {"16", true, 16},
        {"020", true, 16},
        {"0x10", true, 16},
        {"08", false, 0},
        {"0x", false, 0},
        {"0", false, 0},
        {"3", false, 0},
        {"17", false, 0},
        {"invalid", false, 0},
    };

    for (size_t index = 0; index < ARRAY_LEN(cases); ++index) {
        struct scrcpy_cli_args args = {
            .opts = scrcpy_options_default,
        };
        bool accepted = parse_numeric_option("--min-size-alignment",
                                             cases[index].value, &args);
        assert(accepted == cases[index].accepted);

        if (accepted) {
            assert(args.opts.min_size_alignment == cases[index].alignment);
        }
    }
}

// Check base-zero bitrate values before and after native K/M multiplication.
static void test_bit_rate_numeric_spelling(void) {
    struct {
        char *value;
        bool accepted;
        uint32_t bits_per_second;
    } cases[] = {
        {"010", true, 8},
        {"010K", true, 8000},
        {"0x10K", true, 16000},
        {"0X10m", true, 16000000},
        {"08K", false, 0},
        {"0xK", false, 0},
        {"2M", true, 2000000},
        {"2147483647", true, 2147483647},
        {"2147483648", false, 0},
        {"2147M", true, 2147000000},
        {"2148M", false, 0},
        {"1KK", false, 0},
    };

    for (size_t index = 0; index < ARRAY_LEN(cases); ++index) {
        struct scrcpy_cli_args args = {
            .opts = scrcpy_options_default,
        };
        bool accepted = parse_numeric_option("--video-bit-rate",
                                             cases[index].value, &args);
        assert(accepted == cases[index].accepted);

        if (accepted) {
            assert(args.opts.video_bit_rate == cases[index].bits_per_second);
        }
    }
}

static void test_connection_plan_bootstrap(void) {
    char plan_argument[] = "--seamless-connection-plan={\"version\":1,\"reconnect\":false,"
        "\"selected\":0,\"requiredCapabilities\":5,\"desiredCapabilities\":7,"
        "\"maximumAttempts\":3,\"initialBackoffUs\":\"1000000\",\"maximumBackoffUs\":\"8000000\","
        "\"candidates\":[{\"transport\":\"usb\",\"serial\":\"SYNTHETIC_USB\"}]}";
    char *argv[] = {"scrcpy", "--seamless-machine",
        "--seamless-session-id=01234567-89ab-cdef-0123-456789abcdef",
        "--seamless-parent-pid=123", "--seamless-parent-created=456", plan_argument};
    struct scrcpy_cli_args args = {.opts = scrcpy_options_default};
    bool accepted = scrcpy_parse_args(&args, ARRAY_LEN(argv), argv);
    assert(accepted);
    assert(args.opts.connection_plan == &args.connection_plan);
    assert(!args.opts.connection_plan->reconnect);
    assert(!strcmp(args.opts.connection_plan->targets[0].serial, "SYNTHETIC_USB"));

    argv[1] = "--seamless-mach";
    args = (struct scrcpy_cli_args) {.opts = scrcpy_options_default};
    assert(!scrcpy_parse_args(&args, ARRAY_LEN(argv), argv));

    char *ordinary[] = {"scrcpy", plan_argument};
    args = (struct scrcpy_cli_args) {.opts = scrcpy_options_default};
    accepted = scrcpy_parse_args(&args, ARRAY_LEN(ordinary), ordinary);
    assert(!accepted);

    char *missing[] = {"scrcpy", "--seamless-machine",
        "--seamless-session-id=01234567-89ab-cdef-0123-456789abcdef",
        "--seamless-parent-pid=123", "--seamless-parent-created=456"};
    args = (struct scrcpy_cli_args) {.opts = scrcpy_options_default};
    accepted = scrcpy_parse_args(&args, ARRAY_LEN(missing), missing);
    assert(!accepted);

    char *duplicate[] = {"scrcpy", "--seamless-machine",
        "--seamless-session-id=01234567-89ab-cdef-0123-456789abcdef",
        "--seamless-parent-pid=123", "--seamless-parent-created=456", plan_argument, plan_argument};
    args = (struct scrcpy_cli_args) {.opts = scrcpy_options_default};
    accepted = scrcpy_parse_args(&args, ARRAY_LEN(duplicate), duplicate);
    assert(!accepted);
}

static void test_shortcut_bindings_option(void) {
    struct scrcpy_cli_args args = {.opts = scrcpy_options_default};
    char argument[] = "--shortcut-bindings={\"home\":\"F12\",\"back\":\"\"}";
    char *argv[] = {"scrcpy", argument};
    bool accepted = scrcpy_parse_args(&args, ARRAY_LEN(argv), argv);
    assert(accepted);
    assert(args.opts.shortcut_bindings.actions[SC_SHORTCUT_ACTION_HOME].present);
    assert(args.opts.shortcut_bindings.actions[SC_SHORTCUT_ACTION_HOME].gesture.key == SDLK_F12);
    assert(args.opts.shortcut_bindings.actions[SC_SHORTCUT_ACTION_BACK].disabled);
    memset(argument, 'x', strlen(argument));
    assert(args.opts.shortcut_bindings.actions[SC_SHORTCUT_ACTION_HOME].gesture.key == SDLK_F12);
    char *invalid[] = {"scrcpy", "--shortcut-bindings={\"home\":\"MOD+B\"}"};
    args = (struct scrcpy_cli_args) {.opts = scrcpy_options_default};
    accepted = scrcpy_parse_args(&args, ARRAY_LEN(invalid), invalid);
    assert(!accepted);
}

static void test_hwdec_option(void) {
    struct scrcpy_cli_args args = {.opts = scrcpy_options_default};
    assert(args.opts.hwdec == SC_HWDEC_AUTO);
    char *disabled[] = {"scrcpy", "--hwdec=disabled"};
    assert(scrcpy_parse_args(&args, ARRAY_LEN(disabled), disabled));
    assert(args.opts.hwdec == SC_HWDEC_DISABLED);

    char *automatic[] = {"scrcpy", "--hwdec=auto"};
    args = (struct scrcpy_cli_args) {.opts = scrcpy_options_default};
    assert(scrcpy_parse_args(&args, ARRAY_LEN(automatic), automatic));
    assert(args.opts.hwdec == SC_HWDEC_AUTO);

    char *d3d11va[] = {"scrcpy", "--hwdec=d3d11va"};
    args = (struct scrcpy_cli_args) {.opts = scrcpy_options_default};
#ifdef HAVE_D3D11VA
    assert(scrcpy_parse_args(&args, ARRAY_LEN(d3d11va), d3d11va));
    assert(args.opts.hwdec == SC_HWDEC_D3D11VA);
#else
    assert(!scrcpy_parse_args(&args, ARRAY_LEN(d3d11va), d3d11va));
#endif

    char *invalid[] = {"scrcpy", "--hwdec=other"};
    args = (struct scrcpy_cli_args) {.opts = scrcpy_options_default};
    assert(!scrcpy_parse_args(&args, ARRAY_LEN(invalid), invalid));

    char *av1[] = {"scrcpy", "--hwdec=d3d11va", "--video-codec=av1"};
    args = (struct scrcpy_cli_args) {.opts = scrcpy_options_default};
    assert(!scrcpy_parse_args(&args, ARRAY_LEN(av1), av1));

#ifdef _WIN32
    char *vp8[] = {"scrcpy", "--hwdec=d3d11va", "--video-codec=vp8"};
    args = (struct scrcpy_cli_args) {.opts = scrcpy_options_default};
    assert(!scrcpy_parse_args(&args, ARRAY_LEN(vp8), vp8));

    char *record[] = {"scrcpy", "--hwdec=d3d11va", "--video-codec=vp8",
                      "--no-video-playback", "--record=capture.mkv"};
    args = (struct scrcpy_cli_args) {.opts = scrcpy_options_default};
    assert(scrcpy_parse_args(&args, ARRAY_LEN(record), record));
#endif
}

static void test_parse_shortcut_mods(void) {
    uint8_t mods;
    bool ok;

    ok = sc_parse_shortcut_mods("lctrl", &mods);
    assert(ok);
    assert(mods == SC_SHORTCUT_MOD_LCTRL);

    ok = sc_parse_shortcut_mods("rctrl,lalt", &mods);
    assert(ok);
    assert(mods == (SC_SHORTCUT_MOD_RCTRL | SC_SHORTCUT_MOD_LALT));

    ok = sc_parse_shortcut_mods("lsuper,rsuper,lctrl", &mods);
    assert(ok);
    assert(mods == (SC_SHORTCUT_MOD_LSUPER
                  | SC_SHORTCUT_MOD_RSUPER
                  | SC_SHORTCUT_MOD_LCTRL));

    ok = sc_parse_shortcut_mods("", &mods);
    assert(!ok);

    ok = sc_parse_shortcut_mods("lctrl+", &mods);
    assert(!ok);

    ok = sc_parse_shortcut_mods("lctrl,", &mods);
    assert(!ok);
}

static void test_vpx_and_encoder_constraints(void) {
    struct scrcpy_cli_args args = {.opts = scrcpy_options_default};
    char *vp8_mkv[] = {"scrcpy", "--video-codec=vp8", "--record=capture.mkv",
                      "--ignore-video-encoder-constraints"};
    assert(scrcpy_parse_args(&args, ARRAY_LEN(vp8_mkv), vp8_mkv));
    assert(args.opts.video_codec == SC_CODEC_VP8);
    assert(args.opts.ignore_video_encoder_constraints);

    args = (struct scrcpy_cli_args) {.opts = scrcpy_options_default};
    char *vp8_mp4[] = {"scrcpy", "--video-codec=vp8", "--record=capture.mp4"};
    assert(!scrcpy_parse_args(&args, ARRAY_LEN(vp8_mp4), vp8_mp4));

    args = (struct scrcpy_cli_args) {.opts = scrcpy_options_default};
    char *vp9_mp4[] = {"scrcpy", "--video-codec=vp9", "--record=capture.mp4"};
    assert(scrcpy_parse_args(&args, ARRAY_LEN(vp9_mp4), vp9_mp4));
    assert(args.opts.video_codec == SC_CODEC_VP9);
    assert(!args.opts.ignore_video_encoder_constraints);
}

static void test_terminal_title_option(void) {
    struct scrcpy_cli_args args = {.opts = scrcpy_options_default};
    char *command[] = {"scrcpy", "--no-terminal-title"};
    assert(!args.opts.no_terminal_title);
    assert(scrcpy_parse_args(&args, ARRAY_LEN(command), command));
    assert(args.opts.no_terminal_title);
}

static void
test_clipboard_on_copy_option(void) {
    struct scrcpy_cli_args args = {.opts = scrcpy_options_default};
    char *command[] = {"scrcpy", "--clipboard-sync-on-copy"};
    assert(!args.opts.clipboard_sync_on_copy);
    bool parsed = scrcpy_parse_args(&args, ARRAY_LEN(command), command);
#if defined(_WIN32) || defined(__linux__)
    assert(parsed && args.opts.clipboard_sync_on_copy);
#else
    assert(!parsed);
#endif
}

static void test_display_and_camera_options(void) {
    struct scrcpy_cli_args args = {.opts = scrcpy_options_default};
    char *command[] = {"scrcpy", "--new-display", "--vd-name=Workspace"};
    assert(scrcpy_parse_args(&args, ARRAY_LEN(command), command));
    assert(!strcmp(args.opts.vd_name, "Workspace"));

    char *camera[] = {"scrcpy", "--video-source=camera", "--vd-name=Work"};
    args = (struct scrcpy_cli_args) {.opts = scrcpy_options_default};
    assert(!scrcpy_parse_args(&args, ARRAY_LEN(camera), camera));

    char *invalid[] = {"--vd-name=", "--camera-torch", "--camera-zoom=1.5",
                       "--shortcut-mod=,lalt", "--shortcut-mod=lalt,,ralt"};
    for (size_t i = 0; i < ARRAY_LEN(invalid); ++i) {
        char *bad[] = {"scrcpy", invalid[i]};
        args = (struct scrcpy_cli_args) {.opts = scrcpy_options_default};
        assert(!scrcpy_parse_args(&args, ARRAY_LEN(bad), bad));
    }
}

int main(int argc, char *argv[]) {
    (void) argc;
    (void) argv;

    test_display_and_camera_options();
    test_flag_version();
    test_flag_help();
    test_terminal_title_option();
    test_clipboard_on_copy_option();
    test_generated_option_table();
    test_generated_option_parser();
    test_generated_optional_arguments();
    test_generated_option_help();
    test_options();
    test_options2();
    test_flex_display_window_dimensions();
    test_time_limit_numeric_values();
    test_audio_output_buffer_boundaries();
    test_port_range_components();
    test_max_size_boundaries();
    test_min_size_alignment_values();
    test_bit_rate_numeric_spelling();
    test_hwdec_option();
    test_parse_shortcut_mods();
    test_shortcut_bindings_option();
    test_connection_plan_bootstrap();
    test_vpx_and_encoder_constraints();
    return 0;
}
