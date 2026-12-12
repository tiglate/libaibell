# Thin proxy to ./make.sh so that "make <action>" works.
# make.sh stays the single source of truth for what each action does.
#
#   make build CONFIGURATION=Release
#   make test ARGS="--filter FullyQualifiedName~Flac"
#   make coverage
#   make docs ARGS=--serve
#
# CONFIGURATION given on the make command line or in the environment
# is exported to make.sh. Extra arguments go through ARGS.

ACTIONS := build test coverage format clean docs

.PHONY: $(ACTIONS) help
.DEFAULT_GOAL := help

# Command-line variables are exported to the recipe environment.
export CONFIGURATION

$(ACTIONS):
	@./make.sh $@ $(ARGS)

help:
	@./make.sh || true
