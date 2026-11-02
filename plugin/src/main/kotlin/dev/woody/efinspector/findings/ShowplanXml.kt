package dev.woody.efinspector.findings

import org.w3c.dom.Document
import org.w3c.dom.Element
import org.w3c.dom.Node
import org.xml.sax.InputSource
import java.io.StringReader
import javax.xml.XMLConstants
import javax.xml.parsers.DocumentBuilderFactory

/** Parses showplan XML safely: namespace aware, DTDs refused, no external entities. */
object ShowplanXml {
    const val NS = "http://schemas.microsoft.com/sqlserver/2004/07/showplan"

    fun parse(xml: String): Document {
        val factory = DocumentBuilderFactory.newInstance().apply {
            isNamespaceAware = true
            isXIncludeAware = false
            isExpandEntityReferences = false
            setFeature("http://apache.org/xml/features/disallow-doctype-decl", true)
            setFeature("http://xml.org/sax/features/external-general-entities", false)
            setFeature("http://xml.org/sax/features/external-parameter-entities", false)
            setFeature(XMLConstants.FEATURE_SECURE_PROCESSING, true)
            setAttribute(XMLConstants.ACCESS_EXTERNAL_DTD, "")
            setAttribute(XMLConstants.ACCESS_EXTERNAL_SCHEMA, "")
        }
        val builder = factory.newDocumentBuilder()
        builder.setErrorHandler(null)
        return builder.parse(InputSource(StringReader(xml.removePrefix("﻿"))))
    }

    fun Element.children(name: String): List<Element> {
        val result = ArrayList<Element>()
        var node = firstChild
        while (node != null) {
            if (node is Element && node.namespaceURI == NS && node.localName == name) result += node
            node = node.nextSibling
        }
        return result
    }

    fun Element.child(name: String): Element? = children(name).firstOrNull()

    fun Node.descendants(name: String): List<Element> {
        val list = (if (this is Document) this.getElementsByTagNameNS(NS, name) else (this as Element).getElementsByTagNameNS(NS, name))
        return (0 until list.length).map { list.item(it) as Element }
    }

    fun Element.attr(name: String): String? = if (hasAttribute(name)) getAttribute(name) else null

    fun Element.number(name: String): Double? = attr(name)?.toDoubleOrNull()

    /** The nearest enclosing RelOp, for naming the operator a finding is about. */
    fun Element.enclosingRelOp(): Element? {
        var node: Node? = this
        while (node != null) {
            if (node is Element && node.namespaceURI == NS && node.localName == "RelOp") return node
            node = node.parentNode
        }
        return null
    }

    fun describe(relOp: Element?): String? = relOp?.let { "${it.getAttribute("PhysicalOp")} (node ${it.getAttribute("NodeId")})" }
}
